using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using TrayQuota.Core.Models;
using TrayQuota.Core.Net;
using TrayQuota.Core.Providers;
using TrayQuota.Core.Providers.Amp;
using TrayQuota.Core.Providers.Cursor;

namespace TrayQuota.Core.Tests.Providers;

public class AmpProviderTests
{
    private static readonly Account Acct = TestCtx.AccountOf(ProviderKind.Amp, "amp@example.com");
    private static readonly AmpProvider Provider = new();

    private static string Display(string text) => JsonSerializer.Serialize(new { result = new { displayText = text } });

    private const string Megawatt =
        "Signed in as amp@example.com (example)\n" +
        "Amp Megawatt Tier: agent usage $19.98 of $20.00 remaining (100%), orb usage 737.6h of 750h a1.small " +
        "orb hours remaining (98%) - period 2026-11-09 to 2026-12-09, ends in 29 days\n" +
        "Individual credits: $57.45 remaining (set up auto-reload to avoid running out) - https://ampcode.com/settings";

    private static string Jwt(DateTimeOffset exp, string sub = "user_01") =>
        "e30." + PkcePair.Base64Url(Encoding.UTF8.GetBytes($$"""{"sub":"{{sub}}","exp":{{exp.ToUnixTimeSeconds()}}}""")) + ".sig";

    private static HttpResult Result(string text) => new(200, new Dictionary<string, string>(), Encoding.UTF8.GetBytes(Display(text)));

    [Fact]
    public void Megawatt_MapsAgentUsageOrbHoursAndCredits()
    {
        var m = AmpUsageMapper.Map(Result(Megawatt));

        Assert.Equal("Megawatt", m.Plan);
        var agent = Assert.IsType<ProgressLine>(m.Lines[0]);
        Assert.Equal(("Agent Usage", 0.02, 20, FormatKind.Dollars), (agent.Label, agent.Used, agent.Limit, agent.Format.Kind));
        Assert.Equal(new DateTimeOffset(2026, 12, 9, 0, 0, 0, TimeSpan.Zero), agent.ResetsAt);
        Assert.Equal(30L * 86_400_000, agent.PeriodDurationMs);
        var orb = Assert.IsType<ProgressLine>(m.Lines[1]);
        Assert.Equal(("Orb Hours", 12.4, 750), (orb.Label, orb.Used, orb.Limit));
        Assert.Equal(57.45, ((ValuesLine)m.Lines[2]).Values[0].Number);
        Assert.Equal("amp@example.com", AmpUsageMapper.Email(Result(Megawatt)));
    }

    [Fact]
    public void FreeTier_ReadsPercentAndDollarForms_AndNamesThePlanFree()
    {
        var percent = AmpUsageMapper.Map(Result("Amp Free: 61% remaining today (resets daily)"));
        Assert.Equal("Free", percent.Plan);
        var line = Assert.IsType<ProgressLine>(Assert.Single(percent.Lines));
        Assert.Equal(("Amp Free", 39.0), (line.Label, line.Used));
        Assert.Null(line.ResetsAt);

        var dollars = AmpUsageMapper.Map(Result("Amp Free: $7.50 / $10.00 remaining today"));
        Assert.Equal(25.0, Assert.IsType<ProgressLine>(Assert.Single(dollars.Lines)).Used);
    }

    [Fact]
    public void TextWithNoAllowanceOrNoText_IsAnInvalidResponse()
    {
        foreach (var body in new[] { Display("Signed in as amp@example.com (example)"), """{"result":{}}""", "[]" })
        {
            var e = Assert.Throws<ProviderException>(() => AmpUsageMapper.Map(new HttpResult(200, new Dictionary<string, string>(), Encoding.UTF8.GetBytes(body))));
            Assert.Equal(ProviderErrorKind.InvalidResponse, e.Kind);
        }
    }

    [Fact]
    public void Descriptors_AreInUpstreamOrder()
    {
        var d = Provider.Descriptors(Acct);
        Assert.Equal(["agent", "orbHours", "free", "credits"], d.Select(x => x.Key));
        Assert.Equal("Individual Credits", d[3].Label);
        Assert.Equal("Credits", d[3].Title);
    }

    [Fact]
    public async Task StaleToken_IsRenewedBeforeTheRead_AndTheRotatedRefreshTokenIsSaved()
    {
        var fresh = Jwt(TestCtx.Now.AddMinutes(5));
        var http = new FakeHttp()
            .On(AmpLogin.AuthenticateUrl, 200, $$"""{"access_token":"{{fresh}}","refresh_token":"rotated"}""")
            .On(AmpUsageClient.BalanceUrl, 200, Display(Megawatt));
        var cred = TestCtx.OAuth("stale", "refresh-1", TestCtx.Now.AddSeconds(10));
        var (ctx, creds) = TestCtx.For(Acct, cred, http);

        var snap = await Provider.ReadAsync(ctx, default);

        Assert.Equal("Megawatt", snap.Plan);
        var renew = JsonNode.Parse(http.Requests[0].Body!)!.AsObject();
        Assert.Equal("refresh_token", (string)renew["grant_type"]!);
        Assert.Equal(AmpLogin.ClientId, (string)renew["client_id"]!);
        Assert.Equal("refresh-1", (string)renew["refresh_token"]!);
        var read = http.Requests[1];
        Assert.Equal("Bearer " + fresh, read.Headers!["Authorization"]);
        Assert.Contains("userDisplayBalanceInfo", Encoding.UTF8.GetString(read.Body!));
        var saved = ((OAuthCredential)creds.Credential!).Tokens;
        Assert.Equal((fresh, "rotated"), (saved.AccessToken, saved.RefreshToken));
        Assert.Equal(TestCtx.Now.AddMinutes(5).ToUnixTimeSeconds(), saved.ExpiresAt!.Value.ToUnixTimeSeconds());
    }

    [Fact]
    public async Task RefusedRenewal_IsSignInExpired()
    {
        var http = new FakeHttp().On(AmpLogin.AuthenticateUrl, 400, """{"error":"invalid_grant"}""");
        var cred = TestCtx.OAuth("stale", "refresh-1", TestCtx.Now.AddSeconds(-5));

        var e = await Assert.ThrowsAsync<ProviderException>(() => Provider.ReadAsync(TestCtx.For(Acct, cred, http).Ctx, default));

        Assert.Equal(ProviderErrorKind.SignInExpired, e.Kind);
    }

    [Fact]
    public async Task Login_ShowsTheDeviceCode_NamesTheAccountByEmail_AndSavesIdentityAndExpiry()
    {
        var access = Jwt(TestCtx.Now.AddMinutes(5), "user_77");
        var http = new FakeHttp()
            .On("https://authapi.ampcode.com/user_management/authorize/device", 200,
                """{"device_code":"dc","user_code":"ABCD-1234","expires_in":300,"interval":1,"verification_uri":"https://ampcode.com/x"}""")
            .On(AmpLogin.AuthenticateUrl, 200, $$"""{"access_token":"{{access}}","refresh_token":"r1"}""")
            .On(AmpUsageClient.BalanceUrl, 200, Display(Megawatt));
        var ui = new FakeLoginUi();

        var result = await new AmpLogin(http).LoginAsync(ui, default);

        Assert.Equal("amp@example.com", result.Label);
        Assert.Equal("ABCD-1234", ui.DeviceCodes.Single().Code);
        Assert.Equal("https://ampcode.com/auth/cli/device?user_code=ABCD-1234", ui.DeviceCodes.Single().Url.ToString());
        var tokens = ((OAuthCredential)result.Credential).Tokens;
        Assert.Equal("amp:user_77", tokens.Extra(OAuthTokens.IdentityKey));
        Assert.Equal("r1", tokens.RefreshToken);
        Assert.Equal(TestCtx.Now.AddMinutes(5).ToUnixTimeSeconds(), tokens.ExpiresAt!.Value.ToUnixTimeSeconds());
    }
}
