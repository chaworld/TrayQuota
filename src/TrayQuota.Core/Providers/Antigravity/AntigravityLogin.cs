using System.Text.Json.Nodes;
using TrayQuota.Core.Models;
using TrayQuota.Core.Net;
using TrayQuota.Core.Providers.Claude;

namespace TrayQuota.Core.Providers.Antigravity;

/// Google OAuth sign-in on a loopback redirect (port of AntigravityLogin in BrowserProviderLogins.swift).
public sealed class AntigravityLogin(IHttp http) : IProviderLogin
{
    private readonly IHttp _http = http;

    /// Google OAuth "installed application" client credentials, the pair the Antigravity app ships with.
    /// Google does not treat an installed-app client's "secret" as confidential, and the refresh-token grant
    /// requires it (same trade-off as upstream). It identifies the Antigravity app, not this project or any user,
    /// and grants nothing without the user's own consent and tokens.
    internal const string ClientId = "1071006060591-tmhssin2h21lcre235vtolojh4g403ep.apps.googleusercontent.com";
    internal const string ClientSecret = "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";
    internal const string TokenUrl = "https://oauth2.googleapis.com/token";
    internal const string AuthorizeUrl = "https://accounts.google.com/o/oauth2/v2/auth";
    internal const string UserInfoUrl = "https://www.googleapis.com/oauth2/v1/userinfo?alt=json";
    /// Cloud Code is a Google Cloud API and takes `cloud-platform`; `userinfo.email` names the account.
    internal const string Scopes = "https://www.googleapis.com/auth/cloud-platform https://www.googleapis.com/auth/userinfo.email";

    public async Task<LoginResult> LoginAsync(ILoginUi ui, CancellationToken ct)
    {
        var pkce = PkcePair.Create();
        using var server = LoopbackServer.Start(51121, "/oauth-callback");
        var code = await OAuthKit.AuthorizeInBrowserAsync(ui, AuthorizeUrl, ClientId, Scopes, pkce, server,
            [new("access_type", "offline"), new("prompt", "consent")], ct).ConfigureAwait(false);
        var response = await OAuthKit.PostFormAsync(_http, TokenUrl, new Dictionary<string, string>
        {
            ["client_id"] = ClientId,
            ["client_secret"] = ClientSecret,
            ["code"] = code,
            ["grant_type"] = "authorization_code",
            ["redirect_uri"] = server.RedirectUri(),
            ["code_verifier"] = pkce.Verifier,
        }, ct).ConfigureAwait(false);
        var token = OAuthKit.LoginToken(response);
        var info = await OAuthKit.GetBearerAsync(_http, UserInfoUrl, token.AccessToken, ct).ConfigureAwait(false);
        var user = info.IsSuccess ? ProviderJson.ParseObject(info.Body) : null;
        var email = ProviderJson.Str(user?["email"]);
        var identity = ProviderJson.Str(user?["id"]) ?? email;
        var extras = new Dictionary<string, string>();
        if (identity != null) extras[OAuthTokens.IdentityKey] = identity;
        return new LoginResult(email ?? "Google Account", new OAuthCredential(token.ToTokens(DateTimeOffset.UtcNow, extras)));
    }

    /// Renews with the refresh token (Google returns no new refresh token; the access token lasts `expires_in`, default 1h).
    internal static async Task<OAuthGrant> RefreshAsync(string refreshToken, IHttp http, DateTimeOffset now, CancellationToken ct)
    {
        var response = await http.SendAsync(HttpRequestSpec.PostForm(TokenUrl, new KeyValuePair<string, string>[]
        {
            new("client_id", ClientId), new("client_secret", ClientSecret), new("refresh_token", refreshToken), new("grant_type", "refresh_token"),
        }), ct).ConfigureAwait(false);
        var token = OAuthKit.Renewal(response, ProviderKind.Antigravity);
        return new OAuthGrant(token.AccessToken, null, ServerTime.After(now, token.ExpiresIn ?? 3600));
    }
}
