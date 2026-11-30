using System.Text;
using TrayQuota.Core.Models;
using TrayQuota.Core.Net;
using TrayQuota.Core.Providers;
using TrayQuota.Core.Providers.Claude;

namespace TrayQuota.Core.Tests.Providers;

[Collection("BrowserLauncher")]
public sealed class ClaudeProviderTests : IDisposable
{
    private const string Usage = "https://api.anthropic.com/api/oauth/usage";
    private const string Grants = "https://api.anthropic.com/api/oauth/usage?cedar_ember=1";
    private const string Profile = "https://api.anthropic.com/api/oauth/profile";
    private const string Token = "https://platform.claude.com/v1/oauth/token";

    private readonly Action<Uri> _launcher = BrowserLauncher.Open;
    public void Dispose() => BrowserLauncher.Open = _launcher;

    private static readonly Account Acct = TestCtx.AccountOf(ProviderKind.Claude);
    private readonly ClaudeProvider _provider = new();

    private static string ProfileJson(string orgType, string? tier = null) =>
        "{\"account\":{\"uuid\":\"acc-1\",\"email\":\"me@example.com\"},\"organization\":{\"uuid\":\"org-1\",\"organization_type\":\"" + orgType + "\""
        + (tier == null ? "" : ",\"rate_limit_tier\":\"" + tier + "\"") + "}}";

    private const string FullUsage = """
        {"five_hour":{"utilization":12.5,"resets_at":"2026-07-13T05:00:00Z"},
         "seven_day":{"utilization":40,"resets_at":1784000000},
         "seven_day_sonnet":null,
         "limits":[{"kind":"weekly_scoped","scope":{"model":{"display_name":"Fable"}},"percent":7,"resets_at":"2026-07-18T00:00:00Z"}],
         "extra_usage":{"is_enabled":true,"monthly_limit":120000,"used_credits":41800,"currency":"EUR"}}
        """;

    private static FakeHttp Http(string usage, string profile, string grants = """{"cedar_ember":null}""") =>
        new FakeHttp().On(Usage, 200, usage).On(Grants, 200, grants).On(Profile, 200, profile);

    [Fact]
    public async Task MapsUsageWindowsExtraUsageResetsAndPlan()
    {
        var http = Http(FullUsage, ProfileJson("claude_pro", "default_claude_ai"), """
            {"cedar_ember":{"eligible":true,"grants":[
              {"id":"g1","resets_left":2,"ends_at":"2026-07-20T00:00:00Z"},
              {"id":"g2","resets_left":0,"ends_at":"2026-07-21T00:00:00Z"},
              {"id":"g3","resets_left":1,"ends_at":"2026-07-01T00:00:00Z"}]}}
            """);
        var (ctx, creds) = TestCtx.For(Acct, TestCtx.OAuth(), http);

        var s = await _provider.ReadAsync(ctx, default);

        Assert.Equal("Pro", s.Plan);
        Assert.Equal(["Session", "Weekly", "Fable", "Extra usage spent", "Rate Limit Resets"], s.Lines.Select(l => l.Label).ToArray());
        var session = TestCtx.Line<ProgressLine>(s, "Session");
        Assert.Equal(12.5, session.Used);
        Assert.Equal(new DateTimeOffset(2026, 7, 13, 5, 0, 0, TimeSpan.Zero), session.ResetsAt);
        Assert.Equal(18_000_000, session.PeriodDurationMs);
        Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(1784000000), TestCtx.Line<ProgressLine>(s, "Weekly").ResetsAt);
        Assert.Equal(7, TestCtx.Line<ProgressLine>(s, "Fable").Used);
        var extra = TestCtx.Line<ProgressLine>(s, "Extra usage spent");
        Assert.Equal((418, 1200), (extra.Used, extra.Limit));
        Assert.Equal(ProgressFormat.Currency("EUR"), extra.Format);
        var resets = TestCtx.Line<ValuesLine>(s, "Rate Limit Resets");
        Assert.Equal(2, resets.Values[0].Number);
        Assert.Equal("available", resets.Values[0].Label);
        Assert.Equal([new DateTimeOffset(2026, 7, 20, 0, 0, 0, TimeSpan.Zero), new DateTimeOffset(2026, 7, 20, 0, 0, 0, TimeSpan.Zero)], resets.Expiries);
        // The grants request goes out as Claude Code, and the login identity is stored on the credential.
        var grantsRequest = http.Requests.Single(r => r.Url.ToString().Contains("cedar_ember"));
        Assert.StartsWith("claude-cli/", grantsRequest.Headers!["User-Agent"]);
        Assert.Equal("acc-1/org-1", ClaudeProvider.LoginIdentity(((OAuthCredential)creds.Credential!).Tokens));
    }

    [Theory]
    [InlineData("claude_max", "default_claude_max_5x", "Max")]
    [InlineData("claude_max", "default_claude_max_20x", "Ultra")]
    [InlineData("claude_ultra", "default_claude_max_20x", "Ultra")]
    [InlineData("claude_team", "default_claude_max_5x", "Team 5x")]
    [InlineData("claude_enterprise", null, "Enterprise")]
    public async Task ReadsThePlanFromTheProfile(string orgType, string? tier, string expected)
    {
        var (ctx, _) = TestCtx.For(Acct, TestCtx.OAuth(), Http("{}", ProfileJson(orgType, tier)));
        var s = await _provider.ReadAsync(ctx, default);
        Assert.Equal(expected, s.Plan);
        Assert.Equal(expected == "Enterprise" ? "Spend" : null, ClaudeProvider.LineTitles(s.Plan).GetValueOrDefault("Extra usage spent"));
    }

    [Fact]
    public async Task UltraWithoutAFiveHourWindowHasNoSessionRow()
    {
        var usage = """{"five_hour":null,"seven_day":{"utilization":3,"resets_at":null}}""";
        var (ctx, _) = TestCtx.For(Acct, TestCtx.OAuth(), Http(usage, ProfileJson("claude_max", "default_claude_max_20x")));
        var s = await _provider.ReadAsync(ctx, default);
        Assert.Equal("Ultra", s.Plan);
        Assert.Equal(["Weekly"], s.Lines.Select(l => l.Label).ToArray());
        Assert.Null(TestCtx.Line<ProgressLine>(s, "Weekly").ResetsAt);
    }

    [Fact]
    public async Task ExtraUsageWithoutALimitIsAmountSpent_AndOffHidesIt()
    {
        var on = """{"extra_usage":{"is_enabled":true,"used_credits":0,"currency":"JPY","decimal_places":0}}""";
        var (ctx, _) = TestCtx.For(Acct, TestCtx.OAuth(), Http(on, ProfileJson("claude_pro")));
        var spent = TestCtx.Line<ValuesLine>(await _provider.ReadAsync(ctx, default), "Extra usage spent");
        Assert.Equal(new MetricValue(0, MetricKind.Dollars, CurrencyCode: "JPY"), spent.Values.Single());

        var off = """{"extra_usage":{"is_enabled":false,"monthly_limit":100,"used_credits":5}}""";
        var (ctx2, _) = TestCtx.For(Acct, TestCtx.OAuth(), Http(off, ProfileJson("claude_pro")));
        Assert.Empty((await _provider.ReadAsync(ctx2, default)).Lines.OfType<MetricLine>().Where(l => l.Label == "Extra usage spent"));
    }

    [Fact]
    public async Task IneligibleGrantsReadZeroAndANullBlockHidesTheRow()
    {
        var ineligible = Http("{}", ProfileJson("claude_pro"), """{"cedar_ember":{"eligible":false,"grants":[{"id":"g","resets_left":3,"ends_at":"2027-01-01T00:00:00Z"}]}}""");
        var (ctx, _) = TestCtx.For(Acct, TestCtx.OAuth(), ineligible);
        Assert.Equal(0, TestCtx.Line<ValuesLine>(await _provider.ReadAsync(ctx, default), "Rate Limit Resets").Values[0].Number);

        var (ctx2, _) = TestCtx.For(Acct, TestCtx.OAuth(), Http("{}", ProfileJson("claude_pro")));
        Assert.Null((await _provider.ReadAsync(ctx2, default)).Line("Rate Limit Resets"));
    }

    [Fact]
    public async Task PlanAndGrantsAreReadOncePerHourUnlessForced()
    {
        var http = Http(FullUsage, ProfileJson("claude_pro"));
        var state = new ProviderState();
        var (ctx, _) = TestCtx.For(Acct, TestCtx.OAuth(), http, state: state);
        await _provider.ReadAsync(ctx, default);
        var first = http.Requests.Count;
        Assert.Equal(3, first);

        var (again, _) = TestCtx.For(Acct, TestCtx.OAuth(), http, TestCtx.Now.AddMinutes(5), state: state);
        await _provider.ReadAsync(again, default);
        Assert.Equal(first + 1, http.Requests.Count); // usage only

        var (forced, _) = TestCtx.For(Acct, TestCtx.OAuth(), http, TestCtx.Now.AddMinutes(20), forced: true, state: state);
        await _provider.ReadAsync(forced, default);
        Assert.Equal(first + 1 + 3, http.Requests.Count);
    }

    [Fact]
    public async Task SecondaryReadFailuresKeepTheBarsAndTheSavedPlanAndResets()
    {
        var http = new FakeHttp().On(Usage, 200, FullUsage).On(Grants, 500, "{}").On(Profile, 500, "{}");
        var last = new ProviderSnapshot(Acct.CardId, "Claude", "Max", [new ValuesLine("Rate Limit Resets", [new MetricValue(4, MetricKind.Count, "available")])], null, TestCtx.Now.AddHours(-1));
        var (ctx, _) = TestCtx.For(Acct, TestCtx.OAuth(), http, last: last);
        var s = await _provider.ReadAsync(ctx, default);
        Assert.Equal("Max", s.Plan);
        Assert.Equal(4, TestCtx.Line<ValuesLine>(s, "Rate Limit Resets").Values[0].Number);
        Assert.Equal(12.5, TestCtx.Line<ProgressLine>(s, "Session").Used);
    }

    [Fact]
    public async Task UnauthorizedTwiceIsSignInExpired_AfterOneRenewal()
    {
        var http = new FakeHttp().On(Usage, 401, "{}")
            .On(Token, 200, """{"access_token":"new","refresh_token":"r2","expires_in":3600}""");
        var (ctx, creds) = TestCtx.For(Acct, TestCtx.OAuth(), http);
        var e = await Assert.ThrowsAsync<ProviderException>(() => _provider.ReadAsync(ctx, default));
        Assert.Equal(ProviderErrorKind.SignInExpired, e.Kind);
        Assert.Equal(1, http.Requests.Count(r => r.Url.ToString() == Token));
        Assert.Equal("new", ((OAuthCredential)creds.Credential!).Tokens.AccessToken);
    }

    [Fact]
    public async Task ExpiredTokenRenewsWithTheFullScopeThenFallsBackToProfileOnly()
    {
        var http = Http("{}", ProfileJson("claude_pro"))
            .On(Token, 400, """{"error":"invalid_scope"}""")
            .On(Token, 200, """{"access_token":"new","expires_in":3600}""");
        var (ctx, creds) = TestCtx.For(Acct, TestCtx.OAuth(expiresAt: TestCtx.Now.AddMinutes(-1)), http);
        await _provider.ReadAsync(ctx, default);
        var renewals = http.Requests.Where(r => r.Url.ToString() == Token).Select(r => Encoding.UTF8.GetString(r.Body!)).ToList();
        Assert.Equal(2, renewals.Count);
        Assert.Contains("\"scope\":\"user:profile user:inference\"", renewals[0]);
        Assert.Contains("\"scope\":\"user:profile\"", renewals[1]);
        var saved = ((OAuthCredential)creds.Credential!).Tokens;
        Assert.Equal("new", saved.AccessToken);
        Assert.Equal("refresh", saved.RefreshToken);
        Assert.Equal("Bearer new", http.Requests.First(r => r.Url.ToString() == Usage).Headers!["Authorization"]);
    }

    [Fact]
    public async Task RevokedRefreshTokenIsSignInExpired()
    {
        var http = new FakeHttp().On(Token, 400, """{"error":"invalid_grant"}""");
        var (ctx, _) = TestCtx.For(Acct, TestCtx.OAuth(expiresAt: TestCtx.Now.AddMinutes(-1)), http);
        var e = await Assert.ThrowsAsync<ProviderException>(() => _provider.ReadAsync(ctx, default));
        Assert.Equal(ProviderErrorKind.SignInExpired, e.Kind);
    }

    [Theory]
    [InlineData("7200", 7200)]
    [InlineData(null, 300)]
    public async Task RateLimitCarriesTheWaitAndIsNotAskedAgainInsideIt(string? retryAfter, int expectedSeconds)
    {
        var headers = retryAfter == null ? null : new Dictionary<string, string> { ["Retry-After"] = retryAfter };
        var http = new FakeHttp().On(Usage, 429, "{}", headers);
        var state = new ProviderState();
        var (ctx, _) = TestCtx.For(Acct, TestCtx.OAuth(), http, state: state);
        var e = await Assert.ThrowsAsync<ProviderException>(() => _provider.ReadAsync(ctx, default));
        Assert.Equal(ProviderErrorKind.RateLimited, e.Kind);
        Assert.Equal(TimeSpan.FromSeconds(expectedSeconds), e.RetryAfter);

        var (later, _) = TestCtx.For(Acct, TestCtx.OAuth(), http, TestCtx.Now.AddSeconds(100), state: state);
        var e2 = await Assert.ThrowsAsync<ProviderException>(() => _provider.ReadAsync(later, default));
        Assert.Equal(TimeSpan.FromSeconds(expectedSeconds - 100), e2.RetryAfter);
        Assert.Single(http.Requests);
    }

    [Fact]
    public void DescriptorsFollowTheUpstreamOrderAndResources()
    {
        var d = _provider.Descriptors(Acct);
        Assert.Equal(["session", "weekly", "sonnet", "fable", "extra", "rateLimitResets"], d.Select(x => x.Key).ToArray());
        var extra = d.Single(x => x.Key == "extra");
        Assert.Equal(("Extra usage spent", "Extra Usage"), (extra.Label, extra.Title));
        Assert.Equal(("extraUsage", "usd", ResourceSource.ProgressOrValue), (extra.Resources![0].Key, extra.Resources[0].Unit, extra.Resources[0].Source));
        var resets = d.Single(x => x.Key == "rateLimitResets");
        Assert.True(resets.IsResetCount);
        Assert.Equal(("available", ResourceKind.Balance), (resets.Resources![0].ValueLabel, resets.Resources[0].Kind));
    }

    [Fact]
    public async Task LoginWithAPastedCodeStoresTheProfileIdentity()
    {
        BrowserLauncher.Open = _ => { };
        var http = new FakeHttp()
            .On(Token, 200, """{"access_token":"at","refresh_token":"rt","expires_in":3600}""")
            .On(Profile, 200, ProfileJson("claude_pro"));
        var ui = new FakeLoginUi();
        ui.Pasted.Enqueue("pasted-code");

        var result = await new ClaudeLogin(http).LoginAsync(ui, default);

        Assert.Equal("me@example.com", result.Label);
        var tokens = ((OAuthCredential)result.Credential).Tokens;
        Assert.Equal("acc-1/org-1", tokens.Extra(OAuthTokens.IdentityKey));
        Assert.Equal("rt", tokens.RefreshToken);
        var url = ui.BrowserUrls.Single();
        Assert.Equal("claude.ai", url.Host);
        Assert.Contains("code=true", url.Query);
        Assert.Contains("scope=user%3Aprofile%20user%3Ainference", url.Query);
        var body = Encoding.UTF8.GetString(http.Requests[0].Body!);
        Assert.Contains("\"code\":\"pasted-code\"", body);
        Assert.Contains("\"grant_type\":\"authorization_code\"", body);
    }

    [Fact]
    public async Task LoginFailsWhenTheProfileCannotBeRead()
    {
        BrowserLauncher.Open = _ => { };
        var http = new FakeHttp().On(Token, 200, """{"access_token":"at"}""").On(Profile, 500, "{}");
        var ui = new FakeLoginUi();
        ui.Pasted.Enqueue("code");
        var e = await Assert.ThrowsAsync<LoginException>(() => new ClaudeLogin(http).LoginAsync(ui, default));
        Assert.Contains("profile", e.Message);
    }
}
