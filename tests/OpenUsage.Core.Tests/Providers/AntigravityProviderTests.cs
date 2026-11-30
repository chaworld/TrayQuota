using System.Text;
using OpenUsage.Core.Models;
using OpenUsage.Core.Net;
using OpenUsage.Core.Providers;
using OpenUsage.Core.Providers.Antigravity;

namespace OpenUsage.Core.Tests.Providers;

[Collection("BrowserLauncher")]
public sealed class AntigravityProviderTests : IDisposable
{
    private const string Daily = "https://daily-cloudcode-pa.googleapis.com";
    private const string Prod = "https://cloudcode-pa.googleapis.com";
    private const string Quota = "/v1internal:retrieveUserQuotaSummary";
    private const string Load = "/v1internal:loadCodeAssist";
    private const string Token = "https://oauth2.googleapis.com/token";

    private readonly Action<Uri> _launcher = BrowserLauncher.Open;
    public void Dispose() => BrowserLauncher.Open = _launcher;

    private static readonly Account Acct = TestCtx.AccountOf(ProviderKind.Antigravity);
    private readonly AntigravityProvider _provider = new();

    private static string Bucket(string id, double? fraction = null, string? reset = null) =>
        "{\"bucketId\":\"" + id + "\"" + (fraction == null ? "" : ",\"remainingFraction\":" + fraction.Value.ToString(System.Globalization.CultureInfo.InvariantCulture))
        + (reset == null ? "" : ",\"resetTime\":\"" + reset + "\"") + "}";

    private static string Summary(params string[] buckets) =>
        "{\"groups\":[{\"displayName\":\"fake\",\"buckets\":[" + string.Join(",", buckets) + "]}]}";

    private static readonly string DailySummary = Summary(
        Bucket("gemini-5h", 0.99965, "2027-03-02T14:00:00Z"), Bucket("gemini-weekly", 0.9742, "2027-03-08T09:00:00Z"),
        Bucket("3p-5h", 0.5, "2027-03-02T15:00:00Z"), Bucket("3p-weekly", 0.4, "2027-03-08T09:00:00Z"));

    private static readonly string ProdSummary = Summary(
        Bucket("gemini-5h", 1, "2027-03-02T19:00:00Z"), Bucket("gemini-weekly", 1, "2027-03-09T00:00:00Z"),
        Bucket("3p-5h", 0.9, "2027-03-02T19:00:00Z"), Bucket("3p-weekly", 0.8, "2027-03-09T00:00:00Z"));

    private const string ProLoad = """{"cloudaicompanionProject":"fake-project","currentTier":{"id":"standard-tier","name":"Gemini Code Assist"},"paidTier":{"id":"g1-pro-tier","name":"Google AI Pro"}}""";

    private static FakeHttp Http(string daily, string? prod = null, string load = ProLoad) =>
        new FakeHttp().On(Daily + Quota, 200, daily).On(Prod + Quota, 200, prod ?? ProdSummary)
            .On(Prod + Load, 200, load).On(Daily + Load, 200, load);

    private static string Body(HttpRequestSpec r) => Encoding.UTF8.GetString(r.Body!);

    [Fact]
    public async Task CompleteDailySummaryAnswersWithoutAskingProduction_AndReadsThePlan()
    {
        var http = Http(DailySummary);
        var (ctx, _) = TestCtx.For(Acct, TestCtx.OAuth(), http);

        var s = await _provider.ReadAsync(ctx, default);

        Assert.Equal("Google AI Pro", s.Plan);
        Assert.Equal(["Session", "Weekly", "Claude", "Claude Weekly"], s.Lines.Select(l => l.Label).ToArray());
        var session = TestCtx.Line<ProgressLine>(s, "Session");
        Assert.Equal(0.035, session.Used, 3);
        Assert.Equal(new DateTimeOffset(2027, 3, 2, 14, 0, 0, TimeSpan.Zero), session.ResetsAt);
        Assert.Equal(18_000_000, session.PeriodDurationMs);
        Assert.Equal(2.58, TestCtx.Line<ProgressLine>(s, "Weekly").Used, 4);
        Assert.Equal(604_800_000, TestCtx.Line<ProgressLine>(s, "Weekly").PeriodDurationMs);
        Assert.Equal(60, TestCtx.Line<ProgressLine>(s, "Claude Weekly").Used, 3);
        var quotaCalls = http.Requests.Where(r => r.Url.AbsolutePath == Quota).ToList();
        Assert.Equal(["daily-cloudcode-pa.googleapis.com"], quotaCalls.Select(r => r.Url.Host).ToArray());
        Assert.Contains("\"project\":\"fake-project\"", Body(quotaCalls[0]));
        Assert.Equal("Bearer access", quotaCalls[0].Headers!["Authorization"]);
        Assert.StartsWith("antigravity/hub/", quotaCalls[0].Headers!["User-Agent"]);
        // loadCodeAssist asks production first.
        Assert.Equal("cloudcode-pa.googleapis.com", http.Requests.First(r => r.Url.AbsolutePath == Load).Url.Host);
    }

    [Fact]
    public async Task DailyWinsPerBucket_ProductionFillsOmissions_AndUnusableFractionsFallBack()
    {
        var partial = Summary(Bucket("3p-5h", 0.6, "2027-03-02T10:00:00Z"), Bucket("gemini-5h"));
        var http = Http(partial);
        var (ctx, _) = TestCtx.For(Acct, TestCtx.OAuth(), http);
        var s = await _provider.ReadAsync(ctx, default);

        Assert.Equal(["daily-cloudcode-pa.googleapis.com", "cloudcode-pa.googleapis.com"],
            http.Requests.Where(r => r.Url.AbsolutePath == Quota).Select(r => r.Url.Host).ToArray());
        var claude = TestCtx.Line<ProgressLine>(s, "Claude");
        Assert.Equal(40, claude.Used, 3);
        Assert.Equal(new DateTimeOffset(2027, 3, 2, 10, 0, 0, TimeSpan.Zero), claude.ResetsAt);
        var session = TestCtx.Line<ProgressLine>(s, "Session"); // daily had no usable fraction: production's
        Assert.Equal(0, session.Used, 4);
        Assert.Equal(new DateTimeOffset(2027, 3, 2, 19, 0, 0, TimeSpan.Zero), session.ResetsAt);
        Assert.Equal(20, TestCtx.Line<ProgressLine>(s, "Claude Weekly").Used, 3);
    }

    [Fact]
    public async Task ArgonWeeklyIsInsertedBeforeClaude_OnlyFromAnExplicitWeeklyArgonGroup()
    {
        static string Doc(string group, string argonBuckets) => "{\"groups\":[{\"displayName\":\"" + group + "\",\"buckets\":[" + argonBuckets + "]},"
            + "{\"displayName\":\"Gemini Models\",\"buckets\":[{\"bucketId\":\"gemini-5h\",\"remainingFraction\":0.8},{\"bucketId\":\"gemini-weekly\",\"remainingFraction\":0.7}]},"
            + "{\"displayName\":\"Claude and GPT models\",\"buckets\":[{\"bucketId\":\"3p-5h\",\"remainingFraction\":0.6},{\"bucketId\":\"3p-weekly\",\"remainingFraction\":0.5}]}]}";
        const string argon = """{"bucketId":"test-id","window":"weekly","remainingFraction":0.1,"resetTime":"2027-03-08T09:00:00Z"}""";

        var (ctx, _) = TestCtx.For(Acct, TestCtx.OAuth(), Http(Doc("Gemini 4 Argon", argon)));
        var s = await _provider.ReadAsync(ctx, default);
        Assert.Equal(["Session", "Weekly", "Argon Weekly", "Claude", "Claude Weekly"], s.Lines.Select(l => l.Label).ToArray());
        Assert.Equal(90, TestCtx.Line<ProgressLine>(s, "Argon Weekly").Used, 3);

        foreach (var unusable in new[] { "", """{"bucketId":"test-id","window":"weekly"}""", """{"bucketId":"test-id","window":"weekly","remainingFraction":"unknown"}""",
                     """{"bucketId":"test-id","window":"weekly","remainingFraction":1,"disabled":true}""", """{"bucketId":"gemini-weekly","window":"weekly","remainingFraction":0.1}""" })
        {
            var (c, _) = TestCtx.For(Acct, TestCtx.OAuth(), Http(Doc("Gemini 4 Argon", unusable)));
            var lines = (await _provider.ReadAsync(c, default)).Lines;
            Assert.Equal(["Session", "Weekly", "Claude", "Claude Weekly"], lines.Select(l => l.Label).ToArray());
            Assert.Equal([20, 30, 40, 50], lines.Cast<ProgressLine>().Select(l => Math.Round(l.Used)).ToArray());
        }
    }

    [Fact]
    public async Task OnlyTheArgonGroupCanPopulateTheArgonRow()
    {
        const string argon = """{"bucketId":"test-id","window":"weekly","remainingFraction":0.1}""";
        var doc = "{\"groups\":[{\"displayName\":\"Future Models\",\"buckets\":[" + argon + "]},"
            + "{\"displayName\":\"Gemini Models\",\"buckets\":[{\"bucketId\":\"gemini-5h\",\"remainingFraction\":0.8},{\"bucketId\":\"gemini-weekly\",\"remainingFraction\":0.7}]},"
            + "{\"displayName\":\"Claude\",\"buckets\":[{\"bucketId\":\"3p-5h\",\"remainingFraction\":0.6},{\"bucketId\":\"3p-weekly\",\"remainingFraction\":0.5}]}]}";
        var (ctx, _) = TestCtx.For(Acct, TestCtx.OAuth(), Http(doc));
        Assert.Null((await _provider.ReadAsync(ctx, default)).Line("Argon Weekly"));
    }

    [Fact]
    public async Task PlanBodyIsReadOncePerHourAndAFailedLookupStaysDue()
    {
        var http = new FakeHttp().On(Daily + Quota, 200, DailySummary)
            .On(Prod + Load, 503, "{}").On(Daily + Load, 503, "{}");
        var state = new ProviderState();
        var (ctx, _) = TestCtx.For(Acct, TestCtx.OAuth(), http, state: state);
        var s = await _provider.ReadAsync(ctx, default);
        Assert.Null(s.Plan);
        Assert.Equal("{}", Body(http.Requests.Last(r => r.Url.AbsolutePath == Quota))); // no project without the plan body

        var http2 = Http(DailySummary);
        var (again, _) = TestCtx.For(Acct, TestCtx.OAuth(), http2, state: state);
        Assert.Equal("Google AI Pro", (await _provider.ReadAsync(again, default)).Plan);
        var (third, _) = TestCtx.For(Acct, TestCtx.OAuth(), http2, TestCtx.Now.AddMinutes(10), state: state);
        await _provider.ReadAsync(third, default);
        Assert.Single(http2.Requests, r => r.Url.AbsolutePath == Load);
    }

    [Fact]
    public async Task UnauthorizedRenewsOnceAndRetriesWithTheNewToken()
    {
        var http = new FakeHttp()
            .On(Daily + Quota, 401, "{}").On(Daily + Quota, 200, DailySummary)
            .On(Prod + Quota, 401, "{}")
            .On(Prod + Load, 200, ProLoad)
            .On(Token, 200, """{"access_token":"new-access","expires_in":3600}""");
        var (ctx, creds) = TestCtx.For(Acct, TestCtx.OAuth(), http);

        var s = await _provider.ReadAsync(ctx, default);

        Assert.Equal(0.035, TestCtx.Line<ProgressLine>(s, "Session").Used, 3);
        Assert.Equal(1, http.Requests.Count(r => r.Url.ToString() == Token));
        var tokenBody = Body(http.Requests.Single(r => r.Url.ToString() == Token));
        Assert.Contains("grant_type=refresh_token", tokenBody);
        Assert.Contains("client_id=1071006060591-", tokenBody);
        Assert.Equal("Bearer new-access", http.Requests.Last(r => r.Url.AbsolutePath == Quota).Headers!["Authorization"]);
        var saved = ((OAuthCredential)creds.Credential!).Tokens;
        Assert.Equal(("new-access", "refresh"), (saved.AccessToken, saved.RefreshToken)); // Google sends no new refresh token
    }

    [Fact]
    public async Task UnauthorizedAfterRenewalIsSignInExpired()
    {
        var http = new FakeHttp().On(Daily + Quota, 401, "{}").On(Prod + Quota, 401, "{}").On(Prod + Load, 200, ProLoad)
            .On(Token, 200, """{"access_token":"new-access","expires_in":3600}""");
        var (ctx, _) = TestCtx.For(Acct, TestCtx.OAuth(), http);
        var e = await Assert.ThrowsAsync<ProviderException>(() => _provider.ReadAsync(ctx, default));
        Assert.Equal(ProviderErrorKind.SignInExpired, e.Kind);
        Assert.Equal(1, http.Requests.Count(r => r.Url.ToString() == Token));
    }

    [Fact]
    public async Task RefusedRefreshTokenIsSignInExpired()
    {
        var http = new FakeHttp().On(Token, 400, """{"error":"invalid_grant"}""");
        var (ctx, _) = TestCtx.For(Acct, TestCtx.OAuth(expiresAt: TestCtx.Now.AddMinutes(-1)), http);
        var e = await Assert.ThrowsAsync<ProviderException>(() => _provider.ReadAsync(ctx, default));
        Assert.Equal(ProviderErrorKind.SignInExpired, e.Kind);
    }

    [Fact]
    public async Task RateLimitedAndSubscriptionRequiredAreClassified()
    {
        var limited = new FakeHttp().On(Daily + Quota, 429, "{}", new Dictionary<string, string> { ["retry-after"] = "90" })
            .On(Prod + Quota, 429, "{}").On(Prod + Load, 200, ProLoad);
        var (ctx, _) = TestCtx.For(Acct, TestCtx.OAuth(), limited);
        var e = await Assert.ThrowsAsync<ProviderException>(() => _provider.ReadAsync(ctx, default));
        Assert.Equal((ProviderErrorKind.RateLimited, (TimeSpan?)TimeSpan.FromSeconds(90)), (e.Kind, e.RetryAfter));

        var forbidden = """{"error":{"details":[{"reason":"SUBSCRIPTION_REQUIRED"}]}}""";
        var sub = new FakeHttp().On(Daily + Quota, 403, forbidden).On(Prod + Quota, 403, forbidden).On(Prod + Load, 200, ProLoad);
        var (ctx2, _) = TestCtx.For(Acct, TestCtx.OAuth(), sub);
        var e2 = await Assert.ThrowsAsync<ProviderException>(() => _provider.ReadAsync(ctx2, default));
        Assert.Equal(ProviderErrorKind.Unavailable, e2.Kind);
        Assert.Contains("no Antigravity quota subscription", e2.Message);
    }

    [Fact]
    public async Task UnparsableSummaryIsAnInvalidResponse()
    {
        var (ctx, _) = TestCtx.For(Acct, TestCtx.OAuth(), Http("""{"unexpected":true}""", """{"unexpected":true}"""));
        var e = await Assert.ThrowsAsync<ProviderException>(() => _provider.ReadAsync(ctx, default));
        Assert.Equal(ProviderErrorKind.InvalidResponse, e.Kind);
    }

    [Theory]
    [InlineData("""{"paidTier":{"id":"g1-ultra-lite-tier"}}""", "Google AI Ultra Lite")]
    [InlineData("""{"paidTier":{"id":"other","name":"Google AI Ultra"}}""", "Google AI Ultra")]
    [InlineData("""{"currentTier":{"name":"free tier"}}""", "Free Tier")]
    [InlineData("""{"currentTier":{"name":"   "}}""", null)]
    public async Task PlanNamesAreFormattedLikeUpstream(string load, string? plan)
    {
        var (ctx, _) = TestCtx.For(Acct, TestCtx.OAuth(), Http(DailySummary, load: load));
        Assert.Equal(plan, (await _provider.ReadAsync(ctx, default)).Plan);
    }

    [Fact]
    public void DescriptorsFollowTheUpstreamOrderAndResources()
    {
        var d = _provider.Descriptors(Acct);
        Assert.Equal(["geminiPro", "geminiWeekly", "argonWeekly", "claude", "claudeWeekly"], d.Select(x => x.Key).ToArray());
        Assert.Equal(["Session", "Weekly", "Argon Weekly", "Claude", "Claude Weekly"], d.Select(x => x.Label).ToArray());
        Assert.Equal(["Gemini 5h", "Gemini", "Argon", "Claude 5h", "Claude"], d.Select(x => x.Title).ToArray());
        Assert.Equal(["geminiSession", "geminiWeekly", "argonWeekly", "nonGeminiSession", "nonGeminiWeekly"], d.Select(x => x.Resources![0].Key).ToArray());
    }

    [Fact]
    public async Task LoginWithAPastedCodeNamesTheAccountFromUserInfo()
    {
        BrowserLauncher.Open = _ => { };
        var http = new FakeHttp()
            .On(Token, 200, """{"access_token":"at","refresh_token":"rt","expires_in":3599}""")
            .On("https://www.googleapis.com/oauth2/v1/userinfo", 200, """{"id":"1234","email":"me@gmail.com"}""");
        var ui = new FakeLoginUi();
        ui.Pasted.Enqueue("4/0Abc");

        var result = await new AntigravityLogin(http).LoginAsync(ui, default);

        Assert.Equal("me@gmail.com", result.Label);
        var tokens = ((OAuthCredential)result.Credential).Tokens;
        Assert.Equal("1234", tokens.Extra(OAuthTokens.IdentityKey));
        Assert.Equal("rt", tokens.RefreshToken);
        var url = ui.BrowserUrls.Single();
        Assert.Equal("accounts.google.com", url.Host);
        Assert.Contains("access_type=offline", url.Query);
        Assert.Contains("redirect_uri=http%3A%2F%2Flocalhost%3A51121%2Foauth-callback", url.Query);
        var body = Body(http.Requests[0]);
        Assert.Contains("code=4%2F0Abc", body);
        Assert.Contains("client_secret=GOCSPX-", body);
        Assert.Equal("Bearer at", http.Requests[1].Headers!["Authorization"]);
    }

    [Fact]
    public async Task LoginKeepsTheEmailWhenUserInfoFails()
    {
        BrowserLauncher.Open = _ => { };
        var http = new FakeHttp().On(Token, 200, """{"access_token":"at"}""").On("https://www.googleapis.com/oauth2/v1/userinfo", 500, "{}");
        var ui = new FakeLoginUi();
        ui.Pasted.Enqueue("code");
        var result = await new AntigravityLogin(http).LoginAsync(ui, default);
        Assert.Equal("Google Account", result.Label);
        Assert.Null(((OAuthCredential)result.Credential).Tokens.Extra(OAuthTokens.IdentityKey));
    }
}
