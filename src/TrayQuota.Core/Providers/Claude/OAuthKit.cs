using System.Text;
using System.Text.Json.Nodes;
using TrayQuota.Core.Models;
using TrayQuota.Core.Net;

namespace TrayQuota.Core.Providers.Claude;

/// A token endpoint answer.
internal sealed record TokenFields(string AccessToken, string? RefreshToken, double? ExpiresIn, string? IdToken)
{
    public DateTimeOffset? ExpiresAt(DateTimeOffset now) => ExpiresIn is { } s ? ServerTime.After(now, s) : null;

    public OAuthTokens ToTokens(DateTimeOffset now, Dictionary<string, string>? extras = null) =>
        new(AccessToken, RefreshToken, ExpiresAt(now), extras ?? new Dictionary<string, string>());
}

/// Sign-in plumbing shared by the Claude, Codex and Antigravity ports (OAuthLoginSupport.swift).
internal static class OAuthKit
{
    private static readonly string[] RefusedCodes =
        ["invalid_grant", "refresh_token_expired", "refresh_token_reused", "refresh_token_invalidated"];

    /// RFC 6749 sends `error` as a string; OpenAI also sends `error.code` or a top-level `code`.
    public static string? ErrorCode(HttpResult r)
    {
        var j = ProviderJson.ParseObject(r.Body);
        var error = j?["error"];
        return ProviderJson.Str(error) ?? ProviderJson.Str((error as JsonObject)?["code"]) ?? ProviderJson.Str(j?["code"]);
    }

    /// A renewal answer: only a refusal of the refresh token itself is an expired sign-in; an outage, a rate
    /// limit or a malformed answer fails this refresh like any provider request.
    public static TokenFields Renewal(HttpResult r, ProviderKind kind)
    {
        if (r.Status is 400 or 401 or 403 && ErrorCode(r) is { } code && RefusedCodes.Contains(code))
        {
            AppLog.Warn($"{kind.Id()} sign-in renewal refused: {code}");
            throw ProviderException.SignInExpired(kind);
        }
        if (!r.IsSuccess)
            throw ProviderException.IsRateLimit(r) ? ProviderException.RateLimited(ProviderException.RetryAfterOf(r)) : ProviderException.Failed(r.Status);
        var token = Fields(r.Body);
        if (token == null || token.AccessToken.Length == 0) throw ProviderException.Invalid();
        return token;
    }

    /// A sign-in token answer; non-2xx is a failed sign-in.
    public static TokenFields LoginToken(HttpResult r)
    {
        if (!r.IsSuccess)
        {
            AppLog.Error($"sign-in token exchange answered {r.Status} ({OAuthResponses.SafeError(ErrorCode(r))})");
            throw LoginException.Failed(r.Status);
        }
        return Fields(r.Body) ?? throw LoginException.Invalid();
    }

    private static TokenFields? Fields(byte[] body)
    {
        var j = ProviderJson.ParseObject(body);
        if (j == null || ProviderJson.Str(j["access_token"]) is not { } access) return null;
        return new TokenFields(access, ProviderJson.Str(j["refresh_token"]), ProviderJson.Num(j["expires_in"]), ProviderJson.Str(j["id_token"]));
    }

    public static Task<HttpResult> PostFormAsync(IHttp http, string url, IEnumerable<KeyValuePair<string, string>> fields, CancellationToken ct)
    {
        var sorted = fields.OrderBy(kv => kv.Key, StringComparer.Ordinal).ToList();
        return http.SendAsync(HttpRequestSpec.PostForm(url, sorted, new Dictionary<string, string> { ["Accept"] = "application/json" }), ct);
    }

    public static Task<HttpResult> PostJsonAsync(IHttp http, string url, Dictionary<string, string> fields, CancellationToken ct) =>
        http.SendAsync(HttpRequestSpec.PostJson(url, fields), ct);

    public static Task<HttpResult> GetBearerAsync(IHttp http, string url, string token, CancellationToken ct) =>
        http.SendAsync(HttpRequestSpec.Get(url, new Dictionary<string, string> { ["Authorization"] = "Bearer " + token }), ct);

    /// Opens the authorize page and waits for the code: the loopback redirect or a pasted code, whichever comes first.
    public static async Task<string> AuthorizeInBrowserAsync(
        ILoginUi ui, string authorizeUrl, string clientId, string scopes, PkcePair pkce, LoopbackServer server,
        IEnumerable<KeyValuePair<string, string>> extraQuery, CancellationToken ct)
    {
        var query = new List<KeyValuePair<string, string>>
        {
            new("client_id", clientId), new("response_type", "code"), new("redirect_uri", server.RedirectUri()), new("scope", scopes),
            new("code_challenge", pkce.Challenge), new("code_challenge_method", "S256"), new("state", pkce.State),
        };
        query.AddRange(extraQuery);
        var url = new Uri(authorizeUrl + "?" + string.Join("&", query.Select(kv => Uri.EscapeDataString(kv.Key) + "=" + Uri.EscapeDataString(kv.Value))));
        await ui.ShowBrowserAsync(url, true).ConfigureAwait(false);
        BrowserLauncher.Open(url);

        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var callback = server.WaitAsync(pkce.State, linked.Token);
        var pasted = ui.NextPastedCodeAsync(linked.Token);
        var first = await Task.WhenAny(callback, pasted).ConfigureAwait(false);
        linked.Cancel();
        Task loser = first == callback ? pasted : callback;
        _ = loser.ContinueWith(t => _ = t.Exception, TaskContinuationOptions.OnlyOnFaulted);
        ct.ThrowIfCancellationRequested();
        if (first == pasted)
            return OAuthResponses.CodeFromPasted(await pasted.ConfigureAwait(false), pkce.State);
        var q = await callback.ConfigureAwait(false);
        if (!q.TryGetValue("state", out var st) || st != pkce.State) throw LoginException.InvalidState();
        if (q.TryGetValue("error", out var err)) throw new LoginException($"Authorization failed: {OAuthResponses.SafeError(err)}");
        if (!q.TryGetValue("code", out var code) || code.Length == 0) throw new LoginException("The sign-in callback request was invalid.");
        return code;
    }

    public static string FromBase64(string b64) => Encoding.UTF8.GetString(Convert.FromBase64String(b64));
}
