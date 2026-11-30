using System.Text;
using TrayQuota.Core.Models;
using TrayQuota.Core.Net;
using TrayQuota.Core.Providers;
using TrayQuota.Core.Providers.Copilot;

namespace TrayQuota.Core.Tests.Providers;

public class CopilotProviderTests
{
    private static readonly Account Seat = TestCtx.AccountOf(ProviderKind.Copilot, "octocat");
    private static readonly Account Org = TestCtx.AccountOf(ProviderKind.Copilot, "octocorp", "octocorp");
    private static readonly CopilotProvider Provider = new();
    private const string UserUrl = "https://api.github.com/copilot_internal/user";

    private const string Enterprise = """
        {"copilot_plan":"enterprise","quota_reset_date":"2026-12-01",
         "quota_snapshots":{"premium_interactions":{"entitlement":300,"remaining":240,"percent_remaining":80,"overage_permitted":true,"overage_count":4},
                            "chat":{"unlimited":true},"completions":{"entitlement":-1,"remaining":-1}}}
        """;

    private const string OrgReport = """
        {"usageItems":[{"product":"Copilot","grossQuantity":1200.5,"netAmount":3.25},
                       {"product":"Actions","grossQuantity":99,"netAmount":9},
                       {"product":"Copilot","grossQuantity":10,"netAmount":0.75}]}
        """;

    [Fact]
    public async Task Seat_MapsCreditsPercentUsedExtraUsage_AndSuppressesUnlimitedQuotas()
    {
        var http = new FakeHttp().On(UserUrl, 200, Enterprise);

        var snap = await Provider.ReadAsync(TestCtx.For(Seat, TestCtx.OAuth("gho_x", null, null), http).Ctx, default);

        Assert.Equal("Enterprise", snap.Plan);
        var credits = TestCtx.Line<ProgressLine>(snap, "Credits");
        Assert.Equal((20.0, 100.0, FormatKind.Percent), (credits.Used, credits.Limit, credits.Format.Kind));
        Assert.Equal(new DateTimeOffset(2026, 12, 1, 0, 0, 0, TimeSpan.Zero), credits.ResetsAt);
        Assert.Equal(4, TestCtx.Line<ValuesLine>(snap, "Extra Usage").Values[0].Number);
        Assert.DoesNotContain(snap.Lines, l => l.Label is "Chat" or "Completions");
        var req = http.Requests.Single();
        Assert.Equal("token gho_x", req.Headers!["Authorization"]);
        Assert.Equal("vscode/1.96.2", req.Headers["Editor-Version"]);
        Assert.Equal("2025-04-01", req.Headers["X-Github-Api-Version"]);
    }

    [Fact]
    public async Task EnterpriseDomainAccount_ReadsFromTheApiSubdomain()
    {
        var acct = TestCtx.AccountOf(ProviderKind.Copilot, "octocat", null, "octocorp.ghe.com");
        var http = new FakeHttp().On("https://api.octocorp.ghe.com/copilot_internal/user", 200, Enterprise);

        await Provider.ReadAsync(TestCtx.For(acct, TestCtx.OAuth("t", null, null), http).Ctx, default);

        Assert.Equal("api.octocorp.ghe.com", http.Requests.Single().Url.Host);
    }

    [Fact]
    public void LimitedAndTokenBasedAccounts_AreMappedAndAnEmptyBodyIsUnavailable()
    {
        static HttpResult R(string s) => new(200, new Dictionary<string, string>(), Encoding.UTF8.GetBytes(s));
        var free = CopilotUsageMapper.Map(R("""
            {"copilot_plan":"free","limited_user_reset_date":"2026-12-01",
             "limited_user_quotas":{"chat":30,"completions":1000},"monthly_quotas":{"chat":50,"completions":2000}}
            """));
        Assert.Equal(40.0, ((ProgressLine)free.Lines[0]).Used);
        Assert.Equal(50.0, ((ProgressLine)free.Lines[1]).Used);

        var tokenBased = CopilotUsageMapper.Map(R("""{"token_based_billing":true,"quota_snapshots":{"premium_interactions":{"credits_used":12.5}}}"""));
        Assert.Equal(12.5, ((ValuesLine)Assert.Single(tokenBased.Lines)).Values[0].Number);

        var e = Assert.Throws<ProviderException>(() => CopilotUsageMapper.Map(R("{}")));
        Assert.Equal(ProviderErrorKind.Unavailable, e.Kind);
    }

    [Fact]
    public async Task GitHubRateLimit_Is403WithRetryAfter_AndAPlain403IsSignInExpired()
    {
        var limited = new FakeHttp().On(UserUrl, 403, "{}", new Dictionary<string, string> { ["retry-after"] = "60" });
        var e = await Assert.ThrowsAsync<ProviderException>(() =>
            Provider.ReadAsync(TestCtx.For(Seat, TestCtx.OAuth("t", null, null), limited).Ctx, default));
        Assert.Equal(ProviderErrorKind.RateLimited, e.Kind);
        Assert.Equal(TimeSpan.FromSeconds(60), e.RetryAfter);

        var denied = new FakeHttp().On(UserUrl, 401, "{}");
        var e2 = await Assert.ThrowsAsync<ProviderException>(() =>
            Provider.ReadAsync(TestCtx.For(Seat, TestCtx.OAuth("t", null, null), denied).Ctx, default));
        Assert.Equal(ProviderErrorKind.SignInExpired, e2.Kind);
    }

    [Fact]
    public void Domain_BlankIsGitHub_BareNameGetsGheCom_AndOtherHostsAreRefused()
    {
        Assert.Null(GitHubDomain.Parse("")!.Enterprise);
        Assert.Null(GitHubDomain.Parse(" https://www.github.com/x ")!.Enterprise);
        Assert.Equal("octocorp.ghe.com", GitHubDomain.Parse("OctoCorp")!.Enterprise);
        Assert.Equal("octocorp.ghe.com", GitHubDomain.Parse("https://octocorp.ghe.com/login?x=1")!.Enterprise);
        Assert.Null(GitHubDomain.Parse("github.example.com"));
        Assert.Null(GitHubDomain.Parse("-bad-.ghe.com"));
        Assert.Equal("api.octocorp.ghe.com", GitHubDomain.Parse("octocorp")!.ApiUrl("/user").Host);
    }

    [Fact]
    public void Descriptors_DifferByOrganization()
    {
        Assert.Equal(["premium", "extra", "chat", "completions"], Provider.Descriptors(Seat).Select(d => d.Key));
        Assert.Equal(["orgCredits", "orgSpend"], Provider.Descriptors(Org).Select(d => d.Key));
    }

    [Fact]
    public async Task Organization_ReadsBillingWithTheTokenAndSumsOnlyCopilotItems()
    {
        var http = new FakeHttp().On(CopilotUsageClient.OrganizationUsageUrl("octocorp"), 200, OrgReport);

        var snap = await Provider.ReadAsync(TestCtx.For(Org, new ApiKeyCredential("ghp_org"), http).Ctx, default);

        Assert.Equal(1210.5, TestCtx.Line<ValuesLine>(snap, "Org Credits").Values[0].Number);
        var spend = TestCtx.Line<ValuesLine>(snap, "Org Spend").Values[0];
        Assert.Equal((4.0, MetricKind.Dollars), (spend.Number, spend.Kind));
        var req = http.Requests.Single();
        Assert.Equal("https://api.github.com/organizations/octocorp/settings/billing/ai_credit/usage", req.Url.ToString());
        Assert.Equal("Bearer ghp_org", req.Headers!["Authorization"]);
    }

    [Fact]
    public async Task Organization_ErrorsAreSpecific()
    {
        async Task<ProviderException> Fail(int status, string? retry = null)
        {
            var http = new FakeHttp().On(CopilotUsageClient.OrganizationUsageUrl("octocorp"), status, "{}",
                retry == null ? null : new Dictionary<string, string> { ["retry-after"] = retry });
            return await Assert.ThrowsAsync<ProviderException>(() =>
                Provider.ReadAsync(TestCtx.For(Org, new ApiKeyCredential("t"), http).Ctx, default));
        }
        Assert.Equal(ProviderErrorKind.KeyRejected, (await Fail(401)).Kind);
        Assert.Equal(ProviderErrorKind.Unavailable, (await Fail(404)).Kind);
        var limited = await Fail(403, "30");
        Assert.Equal((ProviderErrorKind.RateLimited, (TimeSpan?)TimeSpan.FromSeconds(30)), (limited.Kind, limited.RetryAfter));

        var bad = new FakeHttp().On(CopilotUsageClient.OrganizationUsageUrl("octocorp"), 200, """{"usageItems":[{"product":"Copilot"}]}""");
        var invalid = await Assert.ThrowsAsync<ProviderException>(() =>
            Provider.ReadAsync(TestCtx.For(Org, new ApiKeyCredential("t"), bad).Ctx, default));
        Assert.Equal(ProviderErrorKind.InvalidResponse, invalid.Kind);
    }

    private static FakeHttp DeviceFlow(string host, string apiHost) => new FakeHttp()
        .On($"https://{host}/login/device/code", 200, """{"device_code":"dc","user_code":"WXYZ-1234","expires_in":300,"interval":1,"verification_uri":"https://github.com/login/device"}""")
        .On($"https://{host}/login/oauth/access_token", 200, """{"access_token":"gho_new"}""")
        .On($"https://{apiHost}/user", 200, """{"login":"octocat","id":583231}""");

    [Fact]
    public async Task Login_GitHubCom_BlankDomain_SavesNoDomainAndNamesTheAccountByLogin()
    {
        var http = DeviceFlow("github.com", "api.github.com");
        var ui = new FakeLoginUi();
        ui.Answers.Enqueue("");

        var result = await new CopilotLogin(http).LoginAsync(ui, default);

        Assert.Equal(("octocat", null), (result.Label, result.Domain));
        Assert.Equal("WXYZ-1234", ui.DeviceCodes.Single().Code);
        var tokens = ((OAuthCredential)result.Credential).Tokens;
        Assert.Equal(("gho_new", "github:583231"), (tokens.AccessToken, tokens.Extra(OAuthTokens.IdentityKey)));
        Assert.DoesNotContain(http.Requests, r => r.Url.AbsolutePath == "/copilot_internal/user");
        Assert.Equal("Bearer gho_new", http.Requests.Last().Headers!["Authorization"]);
    }

    [Fact]
    public async Task Login_Ghe_AsksAgainOnABadDomain_ChecksTheSeat_AndSavesTheDomain()
    {
        var http = DeviceFlow("octocorp.ghe.com", "api.octocorp.ghe.com")
            .On("https://api.octocorp.ghe.com/copilot_internal/user", 200, Enterprise);
        var ui = new FakeLoginUi();
        ui.Answers.Enqueue("github.example.com");
        ui.Answers.Enqueue("octocorp");

        var result = await new CopilotLogin(http).LoginAsync(ui, default);

        Assert.Equal("octocorp.ghe.com", result.Domain);
        Assert.Equal("github:octocorp.ghe.com:583231", ((OAuthCredential)result.Credential).Tokens.Extra(OAuthTokens.IdentityKey));
        Assert.Contains(http.Requests, r => r.Url.AbsolutePath == "/copilot_internal/user");
    }

    [Fact]
    public async Task Login_Ghe_WithoutASeat_IsRefused_AndACancelledDomainEndsTheSignIn()
    {
        var http = DeviceFlow("octocorp.ghe.com", "api.octocorp.ghe.com")
            .On("https://api.octocorp.ghe.com/copilot_internal/user", 404, "{}");
        var ui = new FakeLoginUi();
        ui.Answers.Enqueue("octocorp.ghe.com");

        var e = await Assert.ThrowsAsync<ProviderException>(() => new CopilotLogin(http).LoginAsync(ui, default));
        Assert.Equal(ProviderErrorKind.Unavailable, e.Kind);
        Assert.Contains("no Copilot seat on octocorp.ghe.com", e.Message);

        await Assert.ThrowsAsync<LoginException>(() => new CopilotLogin(new FakeHttp()).LoginAsync(new FakeLoginUi(), default));
    }

    [Fact]
    public async Task OrgLogin_ValidatesWithOneRead_AndCarriesTheOrganizationAndAnApiKey()
    {
        var http = new FakeHttp().On(CopilotUsageClient.OrganizationUsageUrl("octocorp"), 200, OrgReport);
        var ui = new FakeLoginUi();
        ui.Answers.Enqueue(" octocorp ");
        ui.Answers.Enqueue("ghp_org");

        var result = await new CopilotOrgLogin(http).LoginAsync(ui, default);

        Assert.Equal(("octocorp", "octocorp"), (result.Label, result.Organization));
        Assert.Equal("ghp_org", Assert.IsType<ApiKeyCredential>(result.Credential).Key);
        Assert.Single(http.Requests);
    }

    [Fact]
    public async Task OrgLogin_RejectedToken_IsUnavailable_AndBlankAnswersCancel()
    {
        var http = new FakeHttp().On(CopilotUsageClient.OrganizationUsageUrl("octocorp"), 401, "{}");
        var ui = new FakeLoginUi();
        ui.Answers.Enqueue("octocorp");
        ui.Answers.Enqueue("bad");

        var e = await Assert.ThrowsAsync<ProviderException>(() => new CopilotOrgLogin(http).LoginAsync(ui, default));
        Assert.Equal(ProviderErrorKind.Unavailable, e.Kind);
        Assert.Equal("GitHub rejected the token.", e.Message);

        var blank = new FakeLoginUi();
        blank.Answers.Enqueue("   ");
        await Assert.ThrowsAsync<LoginException>(() => new CopilotOrgLogin(new FakeHttp()).LoginAsync(blank, default));
    }
}
