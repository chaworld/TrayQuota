using System.Text;
using TrayQuota.Core.Models;
using TrayQuota.Core.Net;
using TrayQuota.Core.Providers;
using TrayQuota.Core.Providers.Grok;
using Xunit;

namespace TrayQuota.Core.Tests;

/// Scripted device-code endpoints shared by the Grok, Muse and OpenCode login tests.
internal static class DeviceFlowFake
{
    public static string Jwt(string payloadJson) =>
        PkcePair.Base64Url(Encoding.UTF8.GetBytes("""{"alg":"none"}""")) + "." + PkcePair.Base64Url(Encoding.UTF8.GetBytes(payloadJson)) + ".sig";

    public static FakeHttp Start(string startUrl, string tokenUrl, string tokenBody, int tokenStatus = 200) =>
        new FakeHttp()
            // The verification page sits on the start URL's own site, as the login now requires.
            .On(startUrl, 200, $$"""{"device_code":"dev-1","user_code":"ABCD-1234","verification_uri":"{{new Uri(startUrl).GetLeftPart(UriPartial.Authority)}}/device","expires_in":600,"interval":1}""")
            .On(tokenUrl, tokenStatus, tokenBody);

    public static string Form(HttpRequestSpec r) => Encoding.UTF8.GetString(r.Body!);
}

public class GrokProviderTests
{
    private const string Billing = "https://cli-chat-proxy.grok.com/v1/billing";
    private const string Settings = "https://cli-chat-proxy.grok.com/v1/settings";
    private const string Token = "https://auth.x.ai/oauth2/token";

    private const string Weekly = """
        {"config":{"currentPeriod":{"type":"USAGE_PERIOD_TYPE_WEEKLY","start":"2026-07-06T21:36:52.140114+00:00","end":"2026-07-13T21:36:52.140114+00:00"},
         "creditUsagePercent":42.5,"onDemandCap":{"val":2500}}}
        """;

    private static readonly Account Acct = TestCtx.AccountOf(ProviderKind.Grok);

    [Fact]
    public async Task MapsWeeklyLimitPayAsYouGoCapAndPlan()
    {
        var http = new FakeHttp().On(Billing, 200, Weekly).On(Settings, 200, """{"subscription_tier_display":" SuperGrok "}""");
        var (ctx, _) = TestCtx.For(Acct, TestCtx.OAuth(), http);

        var snap = await new GrokProvider().ReadAsync(ctx, default);

        Assert.Equal("SuperGrok", snap.Plan);
        var weekly = TestCtx.Line<ProgressLine>(snap, "Weekly limit");
        Assert.Equal(42.5, weekly.Used);
        Assert.Equal(100, weekly.Limit);
        Assert.Equal(new DateTimeOffset(2026, 7, 13, 21, 36, 52, 140, TimeSpan.Zero), weekly.ResetsAt);
        Assert.Equal(7L * 24 * 3600 * 1000, weekly.PeriodDurationMs);
        Assert.Equal("$25 cap", TestCtx.Line<BadgeLine>(snap, "Pay as you go").Text);
        var req = http.Requests[0];
        Assert.Equal("xai-grok-cli", req.Headers!["X-XAI-Token-Auth"]);
        Assert.Equal("Bearer access", req.Headers["Authorization"]);
        Assert.Equal(["weekly", "payAsYouGo"], new GrokProvider().Descriptors(Acct).Select(d => d.Key).ToArray());
    }

    [Fact]
    public async Task AbsentPercentAndCapReadAsZeroAndNoCapBadge()
    {
        const string body = """{"config":{"currentPeriod":{"type":"USAGE_PERIOD_TYPE_WEEKLY","start":"2026-07-06T21:36:52Z","end":"2026-07-13T21:36:52Z"}}}""";
        var http = new FakeHttp().On(Billing, 200, body).On(Settings, 500, "");
        var (ctx, _) = TestCtx.For(Acct, TestCtx.OAuth(), http);

        var snap = await new GrokProvider().ReadAsync(ctx, default);

        Assert.Equal(0, TestCtx.Line<ProgressLine>(snap, "Weekly limit").Used);
        Assert.Null(snap.Line("Pay as you go"));
        Assert.Null(snap.Plan);
    }

    [Fact]
    public async Task TeamAccountHasNoPersonalQuotaNotice()
    {
        var http = new FakeHttp().On(Billing, 412, """{"error":"No personal team for this principal"}""")
            .On(Settings, 200, """{"subscription_tier_display":"Team"}""");
        var (ctx, _) = TestCtx.For(Acct, TestCtx.OAuth(), http);

        var snap = await new GrokProvider().ReadAsync(ctx, default);

        Assert.Empty(snap.Lines);
        Assert.Equal("Grok team accounts have no personal quota.", snap.Notice);
        Assert.Equal("Team", snap.Plan);
    }

    [Theory]
    [InlineData("""{"config":{"currentPeriod":{"type":"USAGE_PERIOD_TYPE_WEEKLY","start":"2026-07-13T21:36:52Z","end":"2026-07-06T21:36:52Z"}}}""")]
    [InlineData("""{"config":{"currentPeriod":{"type":"USAGE_PERIOD_TYPE_WEEKLY","start":"2026-07-06T21:36:52Z","end":"2026-07-13T21:36:52Z"},"creditUsagePercent":"high"}}""")]
    [InlineData("""{"config":{"currentPeriod":{"type":"USAGE_PERIOD_TYPE_WEEKLY","start":"2026-07-06T21:36:52Z","end":"2026-07-13T21:36:52Z"},"onDemandCap":{"val":1e300}}}""")]
    [InlineData("{}")]
    public async Task MalformedConfigIsInvalidResponse(string body)
    {
        var (ctx, _) = TestCtx.For(Acct, TestCtx.OAuth(), new FakeHttp().On(Billing, 200, body));
        var e = await Assert.ThrowsAsync<ProviderException>(() => new GrokProvider().ReadAsync(ctx, default));
        Assert.Equal(ProviderErrorKind.InvalidResponse, e.Kind);
    }

    [Fact]
    public async Task A412ThatIsNotTheTeamRefusalIsARequestFailure()
    {
        var (ctx, _) = TestCtx.For(Acct, TestCtx.OAuth(), new FakeHttp().On(Billing, 412, """{"error":"precondition failed"}"""));
        var e = await Assert.ThrowsAsync<ProviderException>(() => new GrokProvider().ReadAsync(ctx, default));
        Assert.Equal(ProviderErrorKind.RequestFailed, e.Kind);
        Assert.Equal(412, e.Status);
    }

    [Fact]
    public async Task UnauthorizedRenewsOnceThenRetriesAndSavesTheNewToken()
    {
        var http = new FakeHttp().On(Billing, 401, "{}").On(Billing, 200, Weekly).On(Settings, 200, "{}")
            .On(Token, 200, """{"access_token":"new-access","refresh_token":"new-refresh","expires_in":3600}""");
        var (ctx, creds) = TestCtx.For(Acct, TestCtx.OAuth(), http);

        var snap = await new GrokProvider().ReadAsync(ctx, default);

        Assert.NotNull(snap.Line("Weekly limit"));
        var renew = http.Requests.Single(r => r.Url.ToString() == Token);
        var form = DeviceFlowFake.Form(renew);
        Assert.Contains("grant_type=refresh_token", form);
        Assert.Contains("client_id=b1a00492-073a-47ea-816f-4c329264a828", form);
        Assert.Equal("new-access", ((OAuthCredential)creds.Credential!).Tokens.AccessToken);
        Assert.Equal("Bearer new-access", http.Requests.Last(r => r.Url.ToString().StartsWith(Settings)).Headers!["Authorization"]);
    }

    [Fact]
    public async Task SecondUnauthorizedOrRefusedRenewalIsSignInExpired()
    {
        var refused = new FakeHttp().On(Billing, 401, "{}").On(Token, 400, """{"error":"invalid_grant"}""");
        var (ctx1, _) = TestCtx.For(Acct, TestCtx.OAuth(), refused);
        var e1 = await Assert.ThrowsAsync<ProviderException>(() => new GrokProvider().ReadAsync(ctx1, default));
        Assert.Equal(ProviderErrorKind.SignInExpired, e1.Kind);

        var noRefresh = new FakeHttp().On(Billing, 401, "{}");
        var (ctx2, _) = TestCtx.For(Acct, TestCtx.OAuth(refresh: null), noRefresh);
        var e2 = await Assert.ThrowsAsync<ProviderException>(() => new GrokProvider().ReadAsync(ctx2, default));
        Assert.Equal(ProviderErrorKind.SignInExpired, e2.Kind);
    }

    [Fact]
    public async Task RateLimitCarriesRetryAfter()
    {
        var http = new FakeHttp().On(Billing, 429, "", new Dictionary<string, string> { ["Retry-After"] = "90" });
        var (ctx, _) = TestCtx.For(Acct, TestCtx.OAuth(), http);
        var e = await Assert.ThrowsAsync<ProviderException>(() => new GrokProvider().ReadAsync(ctx, default));
        Assert.Equal(ProviderErrorKind.RateLimited, e.Kind);
        Assert.Equal(TimeSpan.FromSeconds(90), e.RetryAfter);
    }

    [Fact]
    public async Task PlanIsReadOnceAnHourUnlessForced()
    {
        var http = new FakeHttp().On(Billing, 200, Weekly).On(Settings, 200, """{"subscription_tier_display":"SuperGrok"}""");
        var state = new ProviderState();
        var (c1, _) = TestCtx.For(Acct, TestCtx.OAuth(), http, state: state);
        await new GrokProvider().ReadAsync(c1, default);
        var (c2, _) = TestCtx.For(Acct, TestCtx.OAuth(), http, TestCtx.Now.AddMinutes(5), state: state);
        var snap = await new GrokProvider().ReadAsync(c2, default);
        Assert.Equal("SuperGrok", snap.Plan);
        Assert.Single(http.Requests, r => r.Url.ToString().StartsWith(Settings));

        var (c3, _) = TestCtx.For(Acct, TestCtx.OAuth(), http, TestCtx.Now.AddMinutes(10), forced: true, state: state);
        await new GrokProvider().ReadAsync(c3, default);
        Assert.Equal(2, http.Requests.Count(r => r.Url.ToString().StartsWith(Settings)));
    }

    [Fact]
    public async Task LoginUsesTheDeviceFlowAndTakesTheEmailAndSubFromTheToken()
    {
        var jwt = DeviceFlowFake.Jwt("""{"sub":"user-1","email":"grok@example.com"}""");
        var http = DeviceFlowFake.Start("https://auth.x.ai/oauth2/device/code", Token,
            $$"""{"access_token":"{{jwt}}","refresh_token":"r1","expires_in":3600}""");
        var ui = new FakeLoginUi();

        var result = await new GrokLogin(http).LoginAsync(ui, default);

        Assert.Equal("grok@example.com", result.Label);
        var tokens = ((OAuthCredential)result.Credential).Tokens;
        Assert.Equal("user-1", result.Credential.Identity);
        Assert.Equal("r1", tokens.RefreshToken);
        Assert.NotNull(tokens.ExpiresAt);
        Assert.Equal("ABCD-1234", ui.DeviceCodes.Single().Code);
        var start = DeviceFlowFake.Form(http.Requests[0]);
        Assert.Contains("scope=openid%20email%20offline_access%20grok-cli%3Aaccess", start);
        Assert.Contains("client_id=b1a00492-073a-47ea-816f-4c329264a828", start);
    }
}
