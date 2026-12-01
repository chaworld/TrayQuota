using System.Text.Json.Nodes;
using TrayQuota.Core.Models;
using TrayQuota.Core.Net;

namespace TrayQuota.Core.Providers.Grok;

/// What a device sign-in's token endpoint answered (port of upstream OAuthTokenResponse).
internal sealed record DeviceToken(string AccessToken, string? RefreshToken, double? ExpiresIn, string? OrgId)
{
    public OAuthTokens Tokens(DateTimeOffset now, Dictionary<string, string> extras) =>
        new(AccessToken, RefreshToken, ExpiresIn is { } s ? ServerTime.After(now, s) : null, extras.Count == 0 ? null : extras);
}

/// Port of upstream's private deviceAuthorization(...) in DeviceProviderLogins.swift, plus the renewal
/// response check (OAuthTokenResponse.init(renewal:kind:)). Used by the Grok, Muse and OpenCode logins.
internal static class DeviceAuthorization
{
    private static readonly string[] RefusedCodes =
        ["invalid_grant", "refresh_token_expired", "refresh_token_reused", "refresh_token_invalidated"];

    public static async Task<DeviceToken> RunAsync(
        IHttp http, ILoginUi ui, CancellationToken ct,
        string provider, string startUrl, string tokenUrl, string clientId, string? scopes, string deniedMessage,
        IReadOnlyDictionary<string, string>? startFields = null, Uri? verificationPage = null, IEnumerable<string>? extraSites = null)
    {
        var fields = new Dictionary<string, string>(startFields ?? new Dictionary<string, string>()) { ["client_id"] = clientId };
        if (scopes != null) fields["scope"] = scopes;
        var start = await PostFormAsync(http, startUrl, fields, ct).ConfigureAwait(false);
        if (!start.IsSuccess) throw LoginException.Failed(start.Status);
        var json = start.Json() as JsonObject ?? throw LoginException.Invalid();
        var deviceCode = ParseKit.Str(json["device_code"]) ?? throw LoginException.Invalid();
        var userCode = ParseKit.Str(json["user_code"]) ?? throw LoginException.Invalid();
        var expiresIn = ParseKit.Number(json["expires_in"]) ?? throw LoginException.Invalid();
        var interval = ParseKit.Number(json["interval"]) ?? 5;

        var startUri = new Uri(startUrl);
        var candidates = new List<Uri?>();
        if (verificationPage != null)
            candidates.Add(new Uri(verificationPage + (verificationPage.Query.Length > 0 ? "&" : "?") + "user_code=" + Uri.EscapeDataString(userCode)));
        foreach (var raw in new[] { ParseKit.Str(json["verification_uri_complete"]), ParseKit.Str(json["verification_uri"]) })
            candidates.Add(raw != null && Uri.TryCreate(startUri, raw, out var resolved) ? resolved : null);
        var verificationUrl = candidates.FirstOrDefault(u => VerificationUrl.IsTrusted(u, startUri, extraSites))
                              ?? throw LoginException.Invalid();
        await ui.ShowDeviceCodeAsync(userCode, verificationUrl).ConfigureAwait(false);

        return await DeviceCodePoller.PollAsync(ServerTime.PollInterval(interval), ServerTime.DeviceLifetime(expiresIn), async () =>
        {
            var response = await PostFormAsync(http, tokenUrl, new Dictionary<string, string>
            {
                ["client_id"] = clientId,
                ["device_code"] = deviceCode,
                ["grant_type"] = "urn:ietf:params:oauth:grant-type:device_code",
            }, ct).ConfigureAwait(false);
            var body = response.Json() as JsonObject;
            if (ParseKit.Str(body?["access_token"]) is { } access)
                return DevicePoll<DeviceToken>.Done(new DeviceToken(access, ParseKit.Str(body?["refresh_token"]),
                    ParseKit.Number(body?["expires_in"]), ParseKit.Str(body?["org_id"])));
            return ParseKit.Str(body?["error"]) switch
            {
                "authorization_pending" => DevicePoll<DeviceToken>.Pending(),
                "slow_down" => DevicePoll<DeviceToken>.SlowDown(),
                "expired_token" => DevicePoll<DeviceToken>.Fail($"{provider} device sign-in expired."),
                "access_denied" => DevicePoll<DeviceToken>.Fail(deniedMessage),
                _ => DevicePoll<DeviceToken>.Fail($"{provider} device sign-in failed."),
            };
        }, ct).ConfigureAwait(false);
    }

    /// The renewal answer as a grant. Only a refusal of the refresh token itself is an expired sign-in; an
    /// outage, a rate limit or a malformed answer fails this refresh like any provider request.
    public static OAuthGrant ParseRenewal(HttpResult r, ProviderKind kind, DateTimeOffset now)
    {
        if (r.Status is 400 or 401 or 403 && ErrorCode(r) is { } code && RefusedCodes.Contains(code))
        {
            AppLog.Warn($"{kind.Id()} sign-in renewal refused: {code}");
            throw ProviderException.SignInExpired(kind);
        }
        if (!r.IsSuccess)
            throw ProviderException.IsRateLimit(r)
                ? ProviderException.RateLimited(ProviderException.RetryAfterOf(r))
                : ProviderException.Failed(r.Status);
        var j = r.Json() as JsonObject;
        var access = ParseKit.Str(j?["access_token"]);
        if (string.IsNullOrEmpty(access)) throw ProviderException.Invalid();
        var expiresIn = ParseKit.Number(j?["expires_in"]);
        return new OAuthGrant(access, ParseKit.Str(j?["refresh_token"]), expiresIn is { } s ? ServerTime.After(now, s) : null);
    }

    /// RFC 6749 sends `error` as a string; some providers send `error.code` or a top-level `code`.
    private static string? ErrorCode(HttpResult r)
    {
        var j = r.Json() as JsonObject;
        var error = j?["error"];
        return ParseKit.Str(error) ?? ParseKit.Str((error as JsonObject)?["code"]) ?? ParseKit.Str(j?["code"]);
    }

    public static Task<HttpResult> PostFormAsync(IHttp http, string url, IReadOnlyDictionary<string, string> fields, CancellationToken ct,
        IReadOnlyDictionary<string, string>? headers = null)
    {
        var h = new Dictionary<string, string> { ["Accept"] = "application/json" };
        if (headers != null) foreach (var (k, v) in headers) h[k] = v;
        var ordered = fields.OrderBy(kv => kv.Key, StringComparer.Ordinal);
        return http.SendAsync(HttpRequestSpec.PostForm(url, ordered, h), ct);
    }
}
