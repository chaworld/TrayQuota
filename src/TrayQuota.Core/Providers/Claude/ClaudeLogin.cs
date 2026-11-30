using System.Text.Json.Nodes;
using TrayQuota.Core.Models;
using TrayQuota.Core.Net;

namespace TrayQuota.Core.Providers.Claude;

/// Browser sign-in through claude.ai (port of ClaudeLogin in BrowserProviderLogins.swift).
public sealed class ClaudeLogin(IHttp http) : IProviderLogin
{
    private readonly IHttp _http = http;

    internal static readonly string ClientId = OAuthKit.FromBase64("OWQxYzI1MGEtZTYxYi00NGQ5LTg4ZWQtNTk0NGQxOTYyZjVl");
    internal const string AuthorizeUrl = "https://claude.ai/oauth/authorize";
    internal const string TokenUrl = "https://platform.claude.com/v1/oauth/token";
    /// `/api/oauth/usage` and `/api/oauth/profile` gate on `user:profile`; spending a reset also needs `user:inference`.
    internal const string Scopes = "user:profile user:inference";
    /// What a sign-in from before `user:inference` holds; its refresh falls back to this.
    internal const string ProfileOnlyScopes = "user:profile";

    public async Task<LoginResult> LoginAsync(ILoginUi ui, CancellationToken ct)
    {
        // claude.ai rejects the approval ("Invalid request format") unless state looks like upstream's UUID.
        var pkce = PkcePair.Create() with { State = Guid.NewGuid().ToString().ToUpperInvariant() };
        using var server = LoopbackServer.Start();
        var code = await OAuthKit.AuthorizeInBrowserAsync(ui, AuthorizeUrl, ClientId, Scopes, pkce, server,
            [new("code", "true")], ct).ConfigureAwait(false);
        var response = await OAuthKit.PostJsonAsync(_http, TokenUrl, new Dictionary<string, string>
        {
            ["grant_type"] = "authorization_code",
            ["client_id"] = ClientId,
            ["code"] = code,
            ["state"] = pkce.State,
            ["redirect_uri"] = server.RedirectUri(),
            ["code_verifier"] = pkce.Verifier,
        }, ct).ConfigureAwait(false);
        var token = OAuthKit.LoginToken(response);
        JsonObject? profile;
        try
        {
            var r = await OAuthKit.GetBearerAsync(_http, ClaudeUsageClient.ProfileUrl, token.AccessToken, ct).ConfigureAwait(false);
            if (!r.IsSuccess) throw LoginException.Failed(r.Status);
            profile = ProviderJson.ParseObject(r.Body);
            if (ProviderJson.Str((profile?["account"] as JsonObject)?["uuid"]) == null) throw LoginException.Invalid();
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            AppLog.Error($"claude profile read failed after the token exchange: {e.Message}");
            throw new LoginException("Claude didn’t return your profile. Click Try Again to sign in again.");
        }
        var account = (JsonObject)profile!["account"]!;
        var identity = ClaudeUsageClient.Identity(ProviderJson.Str(account["uuid"])!, ProviderJson.Str((profile["organization"] as JsonObject)?["uuid"]));
        var label = ProviderJson.Str(account["email"]) ?? ProviderJson.Str(profile["email"]) ?? "Claude Account";
        var tokens = token.ToTokens(DateTimeOffset.UtcNow, new Dictionary<string, string> { [OAuthTokens.IdentityKey] = identity });
        return new LoginResult(label, new OAuthCredential(tokens));
    }

    /// Anthropic refuses to widen a sign-in's scopes on refresh with `invalid_scope`; like Claude Code, an
    /// older sign-in then renews with the scopes it has.
    internal static async Task<OAuthGrant> RefreshAsync(string refreshToken, IHttp http, DateTimeOffset now, CancellationToken ct)
    {
        Task<HttpResult> Renew(string scope) => OAuthKit.PostJsonAsync(http, TokenUrl, new Dictionary<string, string>
        {
            ["grant_type"] = "refresh_token",
            ["refresh_token"] = refreshToken,
            ["client_id"] = ClientId,
            ["scope"] = scope,
        }, ct);
        var response = await Renew(Scopes).ConfigureAwait(false);
        if (response.Status == 400 && OAuthKit.ErrorCode(response) == "invalid_scope")
            response = await Renew(ProfileOnlyScopes).ConfigureAwait(false);
        var token = OAuthKit.Renewal(response, ProviderKind.Claude);
        return new OAuthGrant(token.AccessToken, token.RefreshToken, token.ExpiresAt(now));
    }
}
