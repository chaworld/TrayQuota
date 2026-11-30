using System.Text;
using System.Text.Json.Nodes;
using OpenUsage.Core.Models;
using OpenUsage.Core.Net;
using OpenUsage.Core.Providers;
using OpenUsage.Core.Providers.Devin;

namespace OpenUsage.Core.Tests.Providers;

public class DevinProviderTests
{
    private static readonly Account Acct = TestCtx.AccountOf(ProviderKind.Devin, "dev@example.com");
    private static readonly DevinProvider Provider = new();

    private static HttpResult Status(string json, int status = 200) => new(status, new Dictionary<string, string>(), Encoding.UTF8.GetBytes(json));

    private const string Max = """
        {"userStatus":{"email":"dev@example.com","teamId":"t1","planStatus":{"planInfo":{"planName":"Max"},
         "dailyQuotaRemainingPercent":100,"weeklyQuotaRemainingPercent":40,
         "dailyQuotaResetAtUnix":"1792000000","weeklyQuotaResetAtUnix":"1792500000","overageBalanceMicros":"964220000"}}}
        """;

    [Fact]
    public void MaxPlan_MapsDailyWeeklyAndTheExtraBalance()
    {
        var m = DevinUsageMapper.Map(Status(Max));

        Assert.Equal("Max", m.Plan);
        var daily = Assert.IsType<ProgressLine>(m.Lines[0]);
        Assert.Equal(("Daily quota", 0.0, 100.0), (daily.Label, daily.Used, daily.Limit));
        Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(1_792_000_000), daily.ResetsAt);
        Assert.Equal(86_400_000, daily.PeriodDurationMs);
        var weekly = Assert.IsType<ProgressLine>(m.Lines[1]);
        Assert.Equal(("Weekly quota", 60.0), (weekly.Label, weekly.Used));
        Assert.Equal(7 * 86_400_000, weekly.PeriodDurationMs);
        Assert.Equal(964.22, ((ValuesLine)m.Lines[2]).Values[0].Number);
    }

    [Fact]
    public void NegativeBalanceIsZero_AndAMissingShareWithAResetMeansNoneLeft()
    {
        var m = DevinUsageMapper.Map(Status("""
            {"userStatus":{"planStatus":{"dailyQuotaResetAtUnix":"1792000000","overageBalanceMicros":"-5000000"}}}
            """));

        Assert.Equal(100.0, ((ProgressLine)m.Lines[0]).Used);
        Assert.Equal(0.0, ((ValuesLine)m.Lines[1]).Values[0].Number);
        Assert.Null(m.Plan);
    }

    [Fact]
    public void HiddenDailyQuota_ShowsOnlyTheWeeklyRow_AndFallsBackToTheDailyShare()
    {
        var both = DevinUsageMapper.Map(Status("""
            {"userStatus":{"planStatus":{"planInfo":{"hideDailyQuota":true},"dailyQuotaRemainingPercent":10,"weeklyQuotaRemainingPercent":70}}}
            """));
        Assert.Equal("Weekly quota", Assert.Single(both.Lines).Label);
        Assert.Equal(30.0, ((ProgressLine)both.Lines[0]).Used);

        var onlyDaily = DevinUsageMapper.Map(Status("""
            {"userStatus":{"planStatus":{"planInfo":{"hideDailyQuota":true},"dailyQuotaRemainingPercent":10}}}
            """));
        var line = (ProgressLine)Assert.Single(onlyDaily.Lines);
        Assert.Equal(("Weekly quota", 90.0, null), (line.Label, line.Used, line.ResetsAt));
    }

    [Fact]
    public void UnreadableShareOrNoUserStatus_IsInvalid_AndNoQuotaIsUnavailable()
    {
        Assert.Equal(ProviderErrorKind.InvalidResponse, Assert.Throws<ProviderException>(() =>
            DevinUsageMapper.Map(Status("""{"userStatus":{"planStatus":{"dailyQuotaRemainingPercent":"lots"}}}"""))).Kind);
        Assert.Equal(ProviderErrorKind.InvalidResponse, Assert.Throws<ProviderException>(() => DevinUsageMapper.Map(Status("{}"))).Kind);
        Assert.Equal(ProviderErrorKind.Unavailable, Assert.Throws<ProviderException>(() => DevinUsageMapper.Map(Status("""{"userStatus":{}}"""))).Kind);
    }

    [Fact]
    public void Descriptors_AreInUpstreamOrder() =>
        Assert.Equal(["daily", "weekly", "extra"], Provider.Descriptors(Acct).Select(d => d.Key));

    [Fact]
    public async Task Read_PostsTheTokenAsApiKeyToTheSavedServer_AndRejectsAnExpiredSession()
    {
        var http = new FakeHttp()
            .On("https://devin.example/exa.seat_management_pb.SeatManagementService/GetUserStatus", 200, Max);
        var cred = TestCtx.OAuth("devin-session-token$abc", null, null,
            new Dictionary<string, string> { [DevinUsageClient.ApiServerUrlKey] = "https://devin.example" });

        var snap = await Provider.ReadAsync(TestCtx.For(Acct, cred, http).Ctx, default);

        Assert.Equal("Max", snap.Plan);
        var req = http.Requests.Single();
        Assert.Equal("1", req.Headers!["Connect-Protocol-Version"]);
        Assert.Equal("devin-session-token$abc", (string)JsonNode.Parse(req.Body!)!["metadata"]!["apiKey"]!);

        var denied = new FakeHttp().On(DevinUsageClient.DefaultApiServerUrl, 401, "{}");
        var e = await Assert.ThrowsAsync<ProviderException>(() =>
            Provider.ReadAsync(TestCtx.For(Acct, TestCtx.OAuth("t", null, null), denied).Ctx, default));
        Assert.Equal(ProviderErrorKind.SignInExpired, e.Kind);
        Assert.Single(denied.Requests);
    }

    [Fact]
    public async Task Login_UsesALoopbackCallbackOn127001_ExchangesTheCode_AndSavesTheSessionToken()
    {
        string? redirect = null;
        var http = new FakeHttp()
            .On(DevinLogin.TokenUrl, 200, """{"token":"raw-token"}""")
            .On(DevinUsageClient.DefaultApiServerUrl, 200, Max);
        var ui = new CallbackUi(url =>
        {
            var q = System.Web.HttpUtility.ParseQueryString(url.Query);
            redirect = q["redirect_uri"];
            return $"{redirect}?code=the-code&state={q["state"]}";
        });
        BrowserLauncher.Open = _ => { };

        var result = await new DevinLogin(http).LoginAsync(ui, default);

        Assert.Matches(@"^http://127\.0\.0\.1:\d+/callback$", redirect);
        Assert.Equal("dev@example.com", result.Label);
        var tokens = ((OAuthCredential)result.Credential).Tokens;
        Assert.Equal("devin-session-token$raw-token", tokens.AccessToken);
        Assert.Equal("devin:dev@example.com/t1", tokens.Extra(OAuthTokens.IdentityKey));
        var exchange = JsonNode.Parse(http.Requests[0].Body!)!.AsObject();
        Assert.Equal("the-code", (string)exchange["code"]!);
        Assert.False(string.IsNullOrEmpty((string?)exchange["code_verifier"]));
    }

    [Fact]
    public async Task Login_WithAWrongState_IsRefused()
    {
        var http = new FakeHttp();
        var ui = new CallbackUi(url => $"{System.Web.HttpUtility.ParseQueryString(url.Query)["redirect_uri"]}?code=c&state=forged");
        BrowserLauncher.Open = _ => { };

        await Assert.ThrowsAsync<LoginException>(() => new DevinLogin(http).LoginAsync(ui, default));

        Assert.Empty(http.Requests);
    }

    /// Plays the browser: when told to open the sign-in page it calls the redirect the page was given.
    private sealed class CallbackUi(Func<Uri, string> callback) : ILoginUi
    {
        public Task ShowBrowserAsync(Uri url, bool acceptsPastedCode)
        {
            var target = callback(url);
            _ = Task.Run(async () =>
            {
                using var client = new HttpClient();
                try { await client.GetAsync(target); } catch (HttpRequestException) { }
            });
            return Task.CompletedTask;
        }
        public Task ShowDeviceCodeAsync(string userCode, Uri verificationUrl) => Task.CompletedTask;
        public Task<string> NextPastedCodeAsync(CancellationToken ct) => Task.Delay(Timeout.Infinite, ct).ContinueWith<string>(_ => "", ct);
        public Task<string?> AskTextAsync(string title, string hint, bool secret, CancellationToken ct) => Task.FromResult<string?>(null);
    }
}
