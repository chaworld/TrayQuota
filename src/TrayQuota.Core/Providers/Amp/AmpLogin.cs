using TrayQuota.Core.Models;
using TrayQuota.Core.Net;
using TrayQuota.Core.Providers.Cursor;

namespace TrayQuota.Core.Providers.Amp;

/// Amp's device sign-in, under the Amp CLI's own public WorkOS client and through the page `amp login`
/// opens, which carries the browser's Amp session to the confirm step. The account takes the address Amp's
/// usage text reports for it, so the sign-in proves it can read usage.
public sealed class AmpLogin(IHttp http) : IProviderLogin
{
    public const string ClientId = "client_01JNSEYM3V0J5AXK4YXNXRXTGP";
    public const string AuthenticateUrl = "https://authapi.ampcode.com/user_management/authenticate";
    private readonly IHttp _http = http;

    /// WorkOS rotates the refresh token on every renewal and reports no expires_in; the access token's own
    /// exp says when it lapses, five minutes after it was granted.
    public static readonly RefreshGrant Refresh = async (refreshToken, http, now, ct) =>
    {
        var response = await http.SendAsync(HttpRequestSpec.PostJson(AuthenticateUrl, new Dictionary<string, string>
        {
            ["client_id"] = ClientId,
            ["grant_type"] = "refresh_token",
            ["refresh_token"] = refreshToken,
        }), ct).ConfigureAwait(false);
        var token = PortJson.ParseRenewal(response, ProviderKind.Amp);
        return new OAuthGrant(token.AccessToken, token.RefreshToken, PortJson.JwtExpiry(token.AccessToken));
    };

    public async Task<LoginResult> LoginAsync(ILoginUi ui, CancellationToken ct)
    {
        var token = await DeviceAuthorization.RunAsync(
            "Amp", "https://authapi.ampcode.com/user_management/authorize/device", AuthenticateUrl, ClientId, null,
            "Amp device sign-in was denied.", _http, ui, ct,
            verificationPage: new Uri("https://ampcode.com/auth/cli/device")).ConfigureAwait(false);
        var balance = await new AmpUsageClient(_http).FetchBalanceAsync(token.AccessToken, ct).ConfigureAwait(false);
        ProviderException.RequireSuccess(balance, ProviderKind.Amp);
        var userId = PortJson.Str(OAuthResponses.JwtPayload(token.AccessToken)?["sub"]);
        var extras = new Dictionary<string, string>();
        if (userId != null) extras[OAuthTokens.IdentityKey] = "amp:" + userId;
        return new LoginResult(AmpUsageMapper.Email(balance) ?? ProviderKind.Amp.DisplayName(),
            new OAuthCredential(new OAuthTokens(token.AccessToken, token.RefreshToken, PortJson.JwtExpiry(token.AccessToken), extras)));
    }
}
