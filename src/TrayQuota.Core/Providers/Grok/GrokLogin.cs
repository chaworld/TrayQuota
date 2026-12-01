using System.Text.Json.Nodes;
using TrayQuota.Core.Models;
using TrayQuota.Core.Net;

namespace TrayQuota.Core.Providers.Grok;

/// xAI device sign-in (port of upstream GrokLogin). No `api:access` scope: the token can't run Grok models.
public sealed class GrokLogin(IHttp http) : IProviderLogin
{
    public const string ClientId = "b1a00492-073a-47ea-816f-4c329264a828";
    public const string TokenUrl = "https://auth.x.ai/oauth2/token";
    public const string Scopes = "openid email offline_access grok-cli:access";
    private readonly IHttp _http = http;

    public async Task<LoginResult> LoginAsync(ILoginUi ui, CancellationToken ct)
    {
        var token = await DeviceAuthorization.RunAsync(_http, ui, ct, "xAI", "https://auth.x.ai/oauth2/device/code", TokenUrl,
            ClientId, Scopes, "xAI device sign-in failed.", extraSites: ["grok.com"]).ConfigureAwait(false);
        var claims = OAuthResponses.JwtPayload(token.AccessToken);
        var email = ParseKit.Str(claims?["email"]);
        var identity = ParseKit.Str(claims?["sub"]) ?? email;
        var extras = new Dictionary<string, string>();
        if (identity != null) extras[OAuthTokens.IdentityKey] = identity;
        return new LoginResult(email ?? "Grok Account",
            new OAuthCredential(token.Tokens(DateTimeOffset.UtcNow, extras)));
    }

    /// Renews with the refresh token (port of GrokLogin.refresh).
    public static async Task<OAuthGrant> RefreshAsync(string refreshToken, IHttp http, DateTimeOffset now, CancellationToken ct)
    {
        var response = await DeviceAuthorization.PostFormAsync(http, TokenUrl, new Dictionary<string, string>
        {
            ["grant_type"] = "refresh_token",
            ["client_id"] = ClientId,
            ["refresh_token"] = refreshToken,
        }, ct).ConfigureAwait(false);
        return DeviceAuthorization.ParseRenewal(response, ProviderKind.Grok, now);
    }
}
