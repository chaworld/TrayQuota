using System.Text.Json.Nodes;
using OpenUsage.Core.Models;
using OpenUsage.Core.Net;
using OpenUsage.Core.Providers.Grok;

namespace OpenUsage.Core.Providers.OpenCode;

/// OpenCode Console's device sign-in under the OpenCode CLI's own public client (port of upstream OpenCodeLogin).
/// The token is scoped to the workspace picked on the confirm page; each workspace is its own account.
public sealed class OpenCodeLogin(IHttp http) : IProviderLogin
{
    public const string ClientId = "opencode-cli";
    public const string TokenUrl = "https://opencode.ai/console/auth/device/token";
    /// Where the sign-in keeps the workspace it chose; every read names it.
    public const string OrgKey = "org_id";
    private readonly IHttp _http = http;

    public async Task<LoginResult> LoginAsync(ILoginUi ui, CancellationToken ct)
    {
        var token = await DeviceAuthorization.RunAsync(_http, ui, ct, "OpenCode",
            "https://opencode.ai/console/auth/device/code", TokenUrl, ClientId, null, "OpenCode device sign-in was denied.",
            new Dictionary<string, string> { ["supports_org_scope"] = "true" }).ConfigureAwait(false);
        var orgId = token.OrgId ?? throw LoginException.Invalid();
        var response = await _http.SendAsync(HttpRequestSpec.Get("https://opencode.ai/console/api/user",
            new Dictionary<string, string> { ["Authorization"] = $"Bearer {token.AccessToken}", ["x-org-id"] = orgId }), ct).ConfigureAwait(false);
        if (!response.IsSuccess) throw LoginException.Failed(response.Status);
        var user = response.Json() as JsonObject;
        var id = ParseKit.Str(user?["id"]);
        var email = ParseKit.Str(user?["email"]);
        if (id == null || email == null) throw LoginException.Invalid();
        var extras = new Dictionary<string, string> { [OAuthTokens.IdentityKey] = $"opencode:{id}:{orgId}", [OrgKey] = orgId };
        return new LoginResult(email, new OAuthCredential(token.Tokens(DateTimeOffset.UtcNow, extras)));
    }

    /// Renews with the refresh token (port of OpenCodeLogin.refresh).
    public static async Task<OAuthGrant> RefreshAsync(string refreshToken, IHttp http, DateTimeOffset now, CancellationToken ct)
    {
        var response = await DeviceAuthorization.PostFormAsync(http, TokenUrl, new Dictionary<string, string>
        {
            ["client_id"] = ClientId,
            ["grant_type"] = "refresh_token",
            ["refresh_token"] = refreshToken,
        }, ct).ConfigureAwait(false);
        return DeviceAuthorization.ParseRenewal(response, ProviderKind.OpenCode, now);
    }
}
