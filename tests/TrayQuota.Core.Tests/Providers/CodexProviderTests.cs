using System.Net;
using System.Text;
using System.Text.Json;
using TrayQuota.Core.Models;
using TrayQuota.Core.Net;
using TrayQuota.Core.Providers;
using TrayQuota.Core.Providers.Codex;

namespace TrayQuota.Core.Tests.Providers;

[Collection("BrowserLauncher")]
public sealed class CodexProviderTests : IDisposable
{
    private const string Usage = "https://chatgpt.com/backend-api/wham/usage";
    private const string ResetCredits = "https://chatgpt.com/backend-api/wham/rate-limit-reset-credits";
    private const string Counts = "https://chatgpt.com/backend-api/wham/analytics/daily-workspace-usage-counts";
    private const string Token = "https://auth.openai.com/oauth/token";

    // 2026-10-31 08:00 UTC, the day the upstream history fixture is shaped around.
    private static readonly DateTimeOffset Today = new(2026, 10, 31, 8, 0, 0, TimeSpan.Zero);

    private readonly Action<Uri> _launcher = BrowserLauncher.Open;
    public void Dispose() => BrowserLauncher.Open = _launcher;

    private static readonly Account Acct = TestCtx.AccountOf(ProviderKind.Codex);
    private readonly CodexProvider _provider = new();

    private static OAuthCredential Cred(DateTimeOffset? expires = null) =>
        TestCtx.OAuth(expiresAt: expires ?? Today.AddDays(2), extras: new() { ["chatgpt_account_id"] = "acct-fake" });

    // Shaped like ChatGPT's live answer for a Pro sign-in (upstream CodexUsageFixtures.usage).
    private const string ProUsage = """
        {"plan_type":"pro","rate_limit":{"allowed":true,"limit_reached":false,
         "primary_window":{"limit_window_seconds":604800,"reset_after_seconds":481662,"reset_at":1793915535,"used_percent":29},
         "secondary_window":null},"additional_rate_limits":null,"code_review_rate_limit":null,
         "credits":{"approx_cloud_messages":[0,0],"approx_local_messages":[0,0],"balance":"0","has_credits":false,
          "overage_limit_reached":false,"unlimited":false},
         "spend_control":{"individual_limit":null,"reached":false},"rate_limit_reached_type":null,"promo":null,
         "rate_limit_reset_credits":{"applicable_available_count":0,"available_count":0}}
        """;

    private const string CountsBody = """
        {"balance_unit":"credit","group_by":"day","data":[
         {"date":"2026-10-31","clients":[],"totals":{"text_total_tokens":0,"turns":0}},
         {"date":"2026-10-02","clients":[],"totals":{"cached_text_input_tokens":470000000,"credits":16259.4,"text_output_tokens":363029,
          "text_total_tokens":495363029,"threads":40,"turns":392,"uncached_text_input_tokens":25000000,"users":1}},
         {"date":"2026-10-29","clients":[],"totals":{"cached_text_input_tokens":1475954688,"text_output_tokens":2180573,
           "text_total_tokens":1511437552,"threads":60,"turns":86,"uncached_text_input_tokens":33302291,"users":1}},
         {"date":"2026-10-30","clients":[],"totals":{"cached_text_input_tokens":7183232,"text_output_tokens":27164,
          "text_total_tokens":8139475,"threads":0,"turns":0,"uncached_text_input_tokens":929079,"users":0}}]}
        """;

    private static FakeHttp Http(string usage, string counts = CountsBody, string resets = """{"available_count":null}""") =>
        new FakeHttp().On(Usage, 200, usage).On(ResetCredits, 200, resets).On(Counts, 200, counts);

    private static string Usage_(string fields) => "{" + fields + "}";

    [Fact]
    public async Task MapsWindowsPlanCreditsLimitResetsAndHistory()
    {
        var usage = """
            {"plan_type":"prolite","rate_limit":{"primary_window":{"used_percent":30,"limit_window_seconds":18000,"reset_after_seconds":100},
              "secondary_window":{"used_percent":55.5,"limit_window_seconds":604800,"reset_at":1793915535}},
             "additional_rate_limits":[{"limit_name":"GPT-5-Codex-Spark","rate_limit":{"primary_window":{"used_percent":4,"limit_window_seconds":18000},
              "secondary_window":{"used_percent":9,"limit_window_seconds":604800}}}],
             "credits":{"has_credits":true,"balance":"250.9"},
             "spend_control":{"individual_limit":{"used":"12.5","limit":"100","reset_at":1793915535}},
             "rate_limit_reset_credits":{"available_count":2}}
            """;
        var resets = """
            {"available_count":2,"credits":[
              {"id":"a","status":"available","expires_at":"2026-11-05T00:00:00Z","reset_type":"codex_rate_limits"},
              {"id":"b","status":"available","expires_at":1793000000},
              {"id":"c","status":"redeemed","expires_at":"2026-11-01T00:00:00Z"}]}
            """;
        var http = Http(usage, resets: resets);
        var (ctx, _) = TestCtx.For(Acct, Cred(), http, Today);

        var s = await _provider.ReadAsync(ctx, default);

        Assert.Equal("Pro 100", s.Plan);
        Assert.Equal(["Session", "Weekly", "Spark", "Spark Weekly", "Rate Limit Resets", "Credits", "Credit Limit", "Today", "Yesterday", "Last 30 Days"],
            s.Lines.Select(l => l.Label).ToArray());
        var session = TestCtx.Line<ProgressLine>(s, "Session");
        Assert.Equal((30, 18_000_000), (session.Used, session.PeriodDurationMs));
        Assert.Equal(Today.AddSeconds(100), session.ResetsAt);
        Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(1793915535), TestCtx.Line<ProgressLine>(s, "Weekly").ResetsAt);
        Assert.Equal(9, TestCtx.Line<ProgressLine>(s, "Spark Weekly").Used);
        var credits = TestCtx.Line<ValuesLine>(s, "Credits").Values;
        Assert.Equal(new[] { new MetricValue(250 * 0.04, MetricKind.Dollars), new MetricValue(250, MetricKind.Count, "credits") }, credits);
        var limit = TestCtx.Line<ProgressLine>(s, "Credit Limit");
        Assert.Equal((12.5, 100.0, ProgressFormat.Count("credits")), (limit.Used, limit.Limit, limit.Format));
        var r = TestCtx.Line<ValuesLine>(s, "Rate Limit Resets");
        Assert.Equal(2, r.Values[0].Number);
        Assert.Equal([DateTimeOffset.FromUnixTimeSeconds(1793000000), new DateTimeOffset(2026, 11, 5, 0, 0, 0, TimeSpan.Zero)], r.Expiries);
        // history: text tokens per UTC day from the analytics report
        Assert.Equal(0, TestCtx.Line<ValuesLine>(s, "Today").Values[0].Number);
        Assert.Equal(8139475, TestCtx.Line<ValuesLine>(s, "Yesterday").Values[0].Number);
        var last30 = TestCtx.Line<ValuesLine>(s, "Last 30 Days").Values.Single();
        Assert.Equal(new MetricValue(495363029d + 1511437552 + 8139475, MetricKind.Count, "tokens"), last30);
        Assert.Equal("acct-fake", http.Requests[0].Headers!["ChatGPT-Account-Id"]);
        var report = http.Requests.Single(q => q.Url.AbsolutePath.EndsWith("daily-workspace-usage-counts")).Url.Query;
        Assert.Equal("?start_date=2026-10-02&end_date=2026-10-31&group_by=day&workspace_user=true", report);
    }

    [Theory]
    [InlineData("""{ "has_credits": false, "balance": "0" }""", null)]
    [InlineData("""{ "has_credits": false }""", null)]
    [InlineData("""{ "has_credits": true, "balance": "0" }""", 0.0)]
    [InlineData("""{ "balance": 0 }""", 0.0)]
    [InlineData("""{ "has_credits": true, "balance": "1" }""", 1.0)]
    public async Task CreditsHideWhileOffAndShowAtZeroWhileOn(string credits, double? balance)
    {
        var (ctx, _) = TestCtx.For(Acct, Cred(), Http("{\"credits\":" + credits + "}"), Today);
        var line = (await _provider.ReadAsync(ctx, default)).Line("Credits") as ValuesLine;
        Assert.Equal(balance, line?.Values.First(v => v.Kind == MetricKind.Count).Number);
    }

    [Fact]
    public async Task WindowsAreClassifiedByDurationAndHeaderPercentsStandAlone()
    {
        // A weekly window in the primary slot is the Weekly meter.
        var (ctx, _) = TestCtx.For(Acct, Cred(), Http("""{"rate_limit":{"primary_window":{"used_percent":30,"limit_window_seconds":604800}}}"""), Today);
        Assert.Equal(["Weekly"], (await _provider.ReadAsync(ctx, default)).Lines.Where(l => l is ProgressLine).Select(l => l.Label).ToArray());

        // Swapped slots are read by duration.
        var swapped = """{"rate_limit":{"primary_window":{"used_percent":70,"limit_window_seconds":604800},"secondary_window":{"used_percent":20,"limit_window_seconds":18000}}}""";
        var (ctx2, _) = TestCtx.For(Acct, Cred(), Http(swapped), Today);
        var s2 = await _provider.ReadAsync(ctx2, default);
        Assert.Equal((20, 70), (TestCtx.Line<ProgressLine>(s2, "Session").Used, TestCtx.Line<ProgressLine>(s2, "Weekly").Used));

        // An unfamiliar duration stays in its slot with its own period.
        var odd = """{"rate_limit":{"primary_window":{"used_percent":10,"limit_window_seconds":3600}}}""";
        var (ctx3, _) = TestCtx.For(Acct, Cred(), Http(odd), Today);
        Assert.Equal(3_600_000, TestCtx.Line<ProgressLine>(await _provider.ReadAsync(ctx3, default), "Session").PeriodDurationMs);

        // A header percent alone is the slot's meter with the default period.
        var http = new FakeHttp().On(Usage, 200, """{"rate_limit":{}}""", new Dictionary<string, string> { ["x-codex-primary-used-percent"] = "55" })
            .On(ResetCredits, 200, "{}").On(Counts, 200, CountsBody);
        var (ctx4, _) = TestCtx.For(Acct, Cred(), http, Today);
        var session = TestCtx.Line<ProgressLine>(await _provider.ReadAsync(ctx4, default), "Session");
        Assert.Equal((55, 18_000_000L, (DateTimeOffset?)null), (session.Used, session.PeriodDurationMs, session.ResetsAt));
    }

    [Fact]
    public async Task OversizedNumbersAndMalformedResetCountsAreDropped()
    {
        var body = """{"rate_limit":{"primary_window":{"used_percent":42,"limit_window_seconds":1e300}},"rate_limit_reset_credits":{"available_count":1e300},"credits":{"balance":1e300}}""";
        var (ctx, _) = TestCtx.For(Acct, Cred(), Http(body), Today);
        var s = await _provider.ReadAsync(ctx, default);
        Assert.Equal(["Session", "Today", "Yesterday", "Last 30 Days"], s.Lines.Select(l => l.Label).ToArray());
        Assert.Equal(18_000_000, TestCtx.Line<ProgressLine>(s, "Session").PeriodDurationMs);

        var (ctx2, _) = TestCtx.For(Acct, Cred(), Http("""{"rate_limit_reset_credits":{"available_count":null}}"""), Today);
        Assert.Null((await _provider.ReadAsync(ctx2, default)).Line("Rate Limit Resets"));
    }

    [Fact]
    public async Task DedicatedResetListSuppliesTheCountWhenTheUsageBodyHasNone()
    {
        var resets = """{"available_count":1,"credits":[{"id":"a","expires_at":"2026-11-05T00:00:00Z"}]}""";
        var (ctx, _) = TestCtx.For(Acct, Cred(), Http("{}", resets: resets), Today);
        var line = TestCtx.Line<ValuesLine>(await _provider.ReadAsync(ctx, default), "Rate Limit Resets");
        Assert.Equal(1, line.Values[0].Number);
        Assert.Single(line.Expiries!);
    }

    [Fact]
    public async Task UnreadableReportsLeaveNoHistoryRows_AndALaterReadFillsThem()
    {
        var reportsWork = false;
        var http = new FakeHttp().On(Usage, 200, "{}").On(ResetCredits, 500, "{}")
            .On(Counts, _ => new HttpResult(reportsWork ? 200 : 500, new Dictionary<string, string>(), Encoding.UTF8.GetBytes(reportsWork ? CountsBody : "oops")));
        var state = new ProviderState();
        var (ctx, _) = TestCtx.For(Acct, Cred(), http, Today, state: state);
        var s = await _provider.ReadAsync(ctx, default);
        Assert.Empty(s.Lines);

        // Forced: the reports are read again (the report route now answers).
        reportsWork = true;
        var (forced, _) = TestCtx.For(Acct, Cred(), http, Today.AddMinutes(10), forced: true, state: state);
        var s2 = await _provider.ReadAsync(forced, default);
        Assert.Equal(8139475, TestCtx.Line<ValuesLine>(s2, "Yesterday").Values[0].Number);
    }

    [Fact]
    public async Task ReportsAreReadOncePerHourAndAtTheStartOfAUtcDay()
    {
        var http = Http("{}");
        var state = new ProviderState();
        int Reports() => http.Requests.Count(r => r.Url.AbsolutePath.Contains("analytics"));
        var (a, _) = TestCtx.For(Acct, Cred(), http, Today, state: state);
        await _provider.ReadAsync(a, default);
        var (b, _) = TestCtx.For(Acct, Cred(), http, Today.AddMinutes(30), state: state);
        await _provider.ReadAsync(b, default);
        Assert.Equal(1, Reports());
        var (c, _) = TestCtx.For(Acct, Cred(), http, Today.AddMinutes(61), state: state);
        await _provider.ReadAsync(c, default);
        Assert.Equal(2, Reports());
        // Only today and yesterday are asked again (the older days were read).
        Assert.Equal("?start_date=2026-10-30&end_date=2026-10-31&group_by=day&workspace_user=true", http.Requests.Last(r => r.Url.AbsolutePath.Contains("analytics")).Url.Query);
        var (d, _) = TestCtx.For(Acct, Cred(), http, Today.AddHours(17), state: state);
        await _provider.ReadAsync(d, default);
        Assert.Equal(3, Reports());
    }

    [Fact]
    public async Task ARateLimitedReportHoldsHistoryUntilItsRetryAfter()
    {
        var http = new FakeHttp().On(Usage, 200, "{}").On(ResetCredits, 200, "{}")
            .On(Counts, 429, "{}", new Dictionary<string, string> { ["retry-after"] = "7200" });
        var state = new ProviderState();
        var (a, _) = TestCtx.For(Acct, Cred(), http, Today, state: state);
        await _provider.ReadAsync(a, default);
        var (b, _) = TestCtx.For(Acct, Cred(), http, Today.AddMinutes(90), state: state);
        await _provider.ReadAsync(b, default);
        Assert.Single(http.Requests, r => r.Url.AbsolutePath.Contains("analytics"));
    }

    [Fact]
    public async Task UnauthorizedRenewsOnceThenIsSignInExpired()
    {
        var http = new FakeHttp().On(Usage, 401, "{}").On(Token, 200, """{"access_token":"new.jwt.x","expires_in":3600}""");
        var (ctx, creds) = TestCtx.For(Acct, Cred(), http, Today);
        var e = await Assert.ThrowsAsync<ProviderException>(() => _provider.ReadAsync(ctx, default));
        Assert.Equal(ProviderErrorKind.SignInExpired, e.Kind);
        Assert.Equal("new.jwt.x", ((OAuthCredential)creds.Credential!).Tokens.AccessToken);
    }

    [Fact]
    public async Task ExpiredSessionOnRenewalIsSignInExpired()
    {
        var http = new FakeHttp().On(Token, 400, """{"error":{"code":"refresh_token_expired"}}""");
        var (ctx, _) = TestCtx.For(Acct, Cred(Today.AddMinutes(-1)), http, Today);
        var e = await Assert.ThrowsAsync<ProviderException>(() => _provider.ReadAsync(ctx, default));
        Assert.Equal(ProviderErrorKind.SignInExpired, e.Kind);
    }

    [Fact]
    public async Task RateLimitCarriesRetryAfter()
    {
        var http = new FakeHttp().On(Usage, 429, "{}", new Dictionary<string, string> { ["retry-after"] = "120" });
        var (ctx, _) = TestCtx.For(Acct, Cred(), http, Today);
        var e = await Assert.ThrowsAsync<ProviderException>(() => _provider.ReadAsync(ctx, default));
        Assert.Equal((ProviderErrorKind.RateLimited, TimeSpan.FromSeconds(120)), (e.Kind, e.RetryAfter));
    }

    [Fact]
    public async Task RenewalEncodesTheBodyAndReadsTheJwtExpiry()
    {
        var jwt = Jwt(new { exp = 1793919135 });
        var http = new FakeHttp().On(Token, 200, "{\"access_token\":\"" + jwt + "\",\"refresh_token\":\"r2\"}").On(Usage, 200, "{}")
            .On(ResetCredits, 200, "{}").On(Counts, 200, CountsBody);
        var (ctx, creds) = TestCtx.For(Acct, Cred(Today.AddMinutes(2)), http, Today);
        await _provider.ReadAsync(ctx, default);
        Assert.Equal("grant_type=refresh_token&client_id=app_EMoamEEZ73f0CkXaXp7hrann&refresh_token=refresh", Encoding.UTF8.GetString(http.Requests[0].Body!));
        var saved = ((OAuthCredential)creds.Credential!).Tokens;
        Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(1793919135), saved.ExpiresAt);
        Assert.Equal("r2", saved.RefreshToken);
        Assert.Equal("acct-fake", saved.Extra("chatgpt_account_id"));
    }

    [Fact]
    public void DescriptorsFollowTheUpstreamOrder()
    {
        var d = _provider.Descriptors(Acct);
        Assert.Equal(["session", "weekly", "spark", "sparkWeekly", "credits", "creditLimit", "rateLimitResets", "today", "yesterday", "last30"], d.Select(x => x.Key).ToArray());
        Assert.Equal(["Today", "Yesterday", "Last 30 Days"], d.Where(x => x.IsTimeRange).Select(x => x.Label).ToArray());
        var credits = d.Single(x => x.Key == "credits");
        Assert.Equal(("Extra Usage", "credits", ResourceKind.Balance, "credits"), (credits.Title, credits.Resources![0].Unit, credits.Resources[0].Kind, credits.Resources[0].ValueLabel));
        Assert.True(d.Single(x => x.Key == "rateLimitResets").IsResetCount);
    }

    private static string Jwt(object payload)
    {
        static string B64(byte[] b) => Convert.ToBase64String(b).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        return B64(Encoding.UTF8.GetBytes("{\"alg\":\"none\"}")) + "." + B64(JsonSerializer.SerializeToUtf8Bytes(payload)) + ".sig";
    }

    [Fact]
    public async Task LoginWithAPastedCodeReadsAccountIdAndEmailFromTheTokens()
    {
        BrowserLauncher.Open = _ => { };
        var access = Jwt(new Dictionary<string, object> { ["https://api.openai.com/auth"] = new { chatgpt_account_id = "acct-9" } });
        var id = Jwt(new { email = "me@example.com" });
        var http = new FakeHttp().On(Token, 200, "{\"access_token\":\"" + access + "\",\"refresh_token\":\"rt\",\"id_token\":\"" + id + "\",\"expires_in\":3600}");
        var ui = new FakeLoginUi();
        ui.Pasted.Enqueue("code-1");

        var result = await new CodexLogin(http).LoginAsync(ui, default);

        Assert.Equal("me@example.com", result.Label);
        var tokens = ((OAuthCredential)result.Credential).Tokens;
        Assert.Equal("acct-9", tokens.Extra("chatgpt_account_id"));
        Assert.Equal("acct-9/me@example.com", tokens.Extra(OAuthTokens.IdentityKey));
        var url = ui.BrowserUrls.Single();
        Assert.Equal("auth.openai.com", url.Host);
        Assert.Contains("redirect_uri=http%3A%2F%2Flocalhost%3A1455%2Fauth%2Fcallback", url.Query);
        Assert.Contains("codex_cli_simplified_flow=true", url.Query);
        var body = Encoding.UTF8.GetString(http.Requests[0].Body!);
        Assert.Contains("code=code-1", body);
        Assert.Contains("redirect_uri=http%3A%2F%2Flocalhost%3A1455%2Fauth%2Fcallback", body);
    }

    [Fact]
    public async Task LoginFallsBackToTheDeviceCodeWhenPort1455IsTaken()
    {
        BrowserLauncher.Open = _ => { };
        using var squatter = new HttpListener();
        squatter.Prefixes.Add("http://localhost:1455/");
        squatter.Start();
        var access = Jwt(new Dictionary<string, object> { ["https://api.openai.com/auth"] = new { chatgpt_account_id = "acct-9" } });
        var http = new FakeHttp()
            .On("https://auth.openai.com/api/accounts/deviceauth/usercode", 200, """{"device_auth_id":"dev-1","user_code":"ABCD-1234","interval":1}""")
            .On("https://auth.openai.com/api/accounts/deviceauth/token", 200, """{"authorization_code":"ac","code_verifier":"cv"}""")
            .On(Token, 200, "{\"access_token\":\"" + access + "\",\"refresh_token\":\"rt\"}");
        var ui = new FakeLoginUi();

        var result = await new CodexLogin(http).LoginAsync(ui, default);

        Assert.Equal("ABCD-1234", ui.DeviceCodes.Single().Code);
        Assert.Equal("https://auth.openai.com/codex/device", ui.DeviceCodes.Single().Url.ToString());
        Assert.Equal("ChatGPT Account", result.Label);
        var exchange = Encoding.UTF8.GetString(http.Requests.Last().Body!);
        Assert.Contains("code=ac", exchange);
        Assert.Contains("code_verifier=cv", exchange);
        Assert.Contains("redirect_uri=https%3A%2F%2Fauth.openai.com%2Fdeviceauth%2Fcallback", exchange);
    }
}
