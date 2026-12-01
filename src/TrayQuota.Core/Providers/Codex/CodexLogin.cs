using System.Text.Json.Nodes;
using TrayQuota.Core.Models;
using TrayQuota.Core.Net;
using TrayQuota.Core.Providers.Claude;

namespace TrayQuota.Core.Providers.Codex;

/// ChatGPT sign-in: browser OAuth on loopback port 1455, with a device-code fallback
/// (port of CodexLogin in BrowserProviderLogins.swift).
public sealed class CodexLogin(IHttp http) : IProviderLogin
{
    private readonly IHttp _http = http;

    internal const string ClientId = "app_EMoamEEZ73f0CkXaXp7hrann";
    internal const string AuthorizeUrl = "https://auth.openai.com/oauth/authorize";
    internal const string TokenUrl = "https://auth.openai.com/oauth/token";
    internal const string Scopes = "openid profile email offline_access";
    internal const string DeviceStartUrl = "https://auth.openai.com/api/accounts/deviceauth/usercode";
    internal const string DevicePollUrl = "https://auth.openai.com/api/accounts/deviceauth/token";
    internal const string DeviceVerifyUrl = "https://auth.openai.com/codex/device";
    internal const string DeviceRedirectUri = "https://auth.openai.com/deviceauth/callback";

    public async Task<LoginResult> LoginAsync(ILoginUi ui, CancellationToken ct)
    {
        var pkce = PkcePair.Create();
        LoopbackServer server;
        try { server = LoopbackServer.Start(1455, "/auth/callback"); }
        catch (LoginException) { return await DeviceLoginAsync(ui, ct).ConfigureAwait(false); }
        using (server)
        {
            var code = await OAuthKit.AuthorizeInBrowserAsync(ui, AuthorizeUrl, ClientId, Scopes, pkce, server,
            [
                new("id_token_add_organizations", "true"),
                new("codex_cli_simplified_flow", "true"),
                new("originator", "pi"),
            ], ct).ConfigureAwait(false);
            return await ExchangeAsync(code, pkce.Verifier, server.RedirectUri(), ct).ConfigureAwait(false);
        }
    }

    private async Task<LoginResult> DeviceLoginAsync(ILoginUi ui, CancellationToken ct)
    {
        var start = await OAuthKit.PostJsonAsync(_http, DeviceStartUrl, new Dictionary<string, string> { ["client_id"] = ClientId }, ct).ConfigureAwait(false);
        if (!start.IsSuccess) throw LoginException.Failed(start.Status);
        var startJson = ProviderJson.ParseObject(start.Body);
        var deviceAuthId = ProviderJson.Str(startJson?["device_auth_id"]);
        var userCode = ProviderJson.Str(startJson?["user_code"]);
        if (deviceAuthId == null || userCode == null) throw LoginException.Invalid();
        await ui.ShowDeviceCodeAsync(userCode, new Uri(DeviceVerifyUrl)).ConfigureAwait(false);
        var interval = ProviderJson.Num(startJson!["interval"]) ?? 5;
        var (authCode, verifier) = await DeviceCodePoller.PollAsync(ServerTime.PollInterval(interval), TimeSpan.FromSeconds(900), async () =>
        {
            var r = await OAuthKit.PostJsonAsync(_http, DevicePollUrl,
                new Dictionary<string, string> { ["device_auth_id"] = deviceAuthId, ["user_code"] = userCode }, ct).ConfigureAwait(false);
            if (r.IsSuccess)
            {
                var j = ProviderJson.ParseObject(r.Body);
                var a = ProviderJson.Str(j?["authorization_code"]);
                var v = ProviderJson.Str(j?["code_verifier"]);
                return a != null && v != null ? DevicePoll<(string, string)>.Done((a, v)) : throw LoginException.Invalid();
            }
            if (r.Status is 403 or 404) return DevicePoll<(string, string)>.Pending();
            var error = ProviderJson.Str(ProviderJson.ParseObject(r.Body)?["error"]) ?? "";
            if (error == "deviceauth_authorization_pending") return DevicePoll<(string, string)>.Pending();
            if (error == "slow_down") return DevicePoll<(string, string)>.SlowDown();
            return DevicePoll<(string, string)>.Fail(error == "expired_token" ? "Device sign-in expired." : "Device sign-in failed.");
        }, ct).ConfigureAwait(false);
        return await ExchangeAsync(authCode, verifier, DeviceRedirectUri, ct).ConfigureAwait(false);
    }

    private async Task<LoginResult> ExchangeAsync(string code, string verifier, string redirectUri, CancellationToken ct)
    {
        var response = await OAuthKit.PostFormAsync(_http, TokenUrl, new Dictionary<string, string>
        {
            ["grant_type"] = "authorization_code",
            ["client_id"] = ClientId,
            ["code"] = code,
            ["code_verifier"] = verifier,
            ["redirect_uri"] = redirectUri,
        }, ct).ConfigureAwait(false);
        var token = OAuthKit.LoginToken(response);
        var auth = OAuthResponses.JwtPayload(token.AccessToken)?["https://api.openai.com/auth"] as JsonObject;
        var accountId = ProviderJson.Str(auth?["chatgpt_account_id"]);
        var email = token.IdToken == null ? null : ProviderJson.Str(OAuthResponses.JwtPayload(token.IdToken)?["email"]);
        var extras = new Dictionary<string, string>();
        if (accountId != null) extras["chatgpt_account_id"] = accountId;
        if (accountId != null && email != null) extras[OAuthTokens.IdentityKey] = $"{accountId}/{email}";
        return new LoginResult(email ?? "ChatGPT Account", new OAuthCredential(token.ToTokens(DateTimeOffset.UtcNow, extras)));
    }

    /// Renews with the refresh token; the new access token's expiry is read from its JWT `exp`.
    internal static async Task<OAuthGrant> RefreshAsync(string refreshToken, IHttp http, DateTimeOffset now, CancellationToken ct)
    {
        var response = await http.SendAsync(HttpRequestSpec.PostForm(TokenUrl, new KeyValuePair<string, string>[]
        {
            new("grant_type", "refresh_token"), new("client_id", ClientId), new("refresh_token", refreshToken),
        }), ct).ConfigureAwait(false);
        var token = OAuthKit.Renewal(response, ProviderKind.Codex);
        var exp = ProviderJson.Num(OAuthResponses.JwtPayload(token.AccessToken)?["exp"]);
        return new OAuthGrant(token.AccessToken, token.RefreshToken, exp is { } e && Math.Abs(e) < 2.5e11 ? DateTimeOffset.FromUnixTimeSeconds((long)e) : null);
    }
}
