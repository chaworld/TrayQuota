using System.Text.Json.Nodes;
using TrayQuota.Core.Net;
using TrayQuota.Core.Providers.Cursor;

namespace TrayQuota.Core.Providers.Amp;

/// What a device sign-in granted.
public sealed record DeviceToken(string AccessToken, string? RefreshToken, double? ExpiresIn);

/// Port of upstream deviceAuthorization (DeviceProviderLogins.swift): start the device flow, show the code,
/// poll the token endpoint. Used by the Amp and Copilot sign-ins.
public static class DeviceAuthorization
{
    public static async Task<DeviceToken> RunAsync(
        string provider, string startUrl, string tokenUrl, string clientId, string? scopes, string deniedMessage,
        IHttp http, ILoginUi ui, CancellationToken ct,
        IReadOnlyDictionary<string, string>? headers = null, Uri? verificationPage = null, IEnumerable<string>? extraSites = null)
    {
        var fields = new List<KeyValuePair<string, string>> { new("client_id", clientId) };
        if (scopes != null) fields.Add(new("scope", scopes));
        var start = await http.SendAsync(Form(startUrl, fields, headers), ct).ConfigureAwait(false);
        if (!start.IsSuccess) throw LoginException.Failed(start.Status);
        var json = start.Json() as JsonObject ?? throw LoginException.Invalid();
        var deviceCode = PortJson.Str(json["device_code"]) ?? throw LoginException.Invalid();
        var userCode = PortJson.Str(json["user_code"]) ?? throw LoginException.Invalid();
        var expiresIn = PortJson.Number(json["expires_in"]) ?? throw LoginException.Invalid();
        var interval = PortJson.Number(json["interval"]) ?? 5;

        var baseUri = new Uri(startUrl);
        var candidates = new List<Uri?>();
        if (verificationPage != null)
            candidates.Add(new Uri(verificationPage + (string.IsNullOrEmpty(verificationPage.Query) ? "?" : "&") + "user_code=" + Uri.EscapeDataString(userCode)));
        foreach (var key in new[] { "verification_uri_complete", "verification_uri" })
            candidates.Add(PortJson.Str(json[key]) is { } s && Uri.TryCreate(baseUri, s, out var u) ? u : null);
        var verificationUrl = candidates.FirstOrDefault(u => VerificationUrl.IsTrusted(u, baseUri, extraSites)) ?? throw LoginException.Invalid();
        await ui.ShowDeviceCodeAsync(userCode, verificationUrl).ConfigureAwait(false);

        return await DeviceCodePoller.PollAsync(ServerTime.PollInterval(interval), ServerTime.DeviceLifetime(expiresIn), async () =>
        {
            var response = await http.SendAsync(Form(tokenUrl, [
                new("client_id", clientId),
                new("device_code", deviceCode),
                new("grant_type", "urn:ietf:params:oauth:grant-type:device_code"),
            ], headers), ct).ConfigureAwait(false);
            var body = response.Json() as JsonObject;
            if (PortJson.Str(body?["access_token"]) is { Length: > 0 } access)
                return DevicePoll<DeviceToken>.Done(new DeviceToken(access, PortJson.Str(body?["refresh_token"]), PortJson.Number(body?["expires_in"])));
            return PortJson.Str(body?["error"]) switch
            {
                "authorization_pending" => DevicePoll<DeviceToken>.Pending(),
                "slow_down" => DevicePoll<DeviceToken>.SlowDown(),
                "expired_token" => DevicePoll<DeviceToken>.Fail($"{provider} device sign-in expired."),
                "access_denied" => DevicePoll<DeviceToken>.Fail(deniedMessage),
                _ => DevicePoll<DeviceToken>.Fail($"{provider} device sign-in failed."),
            };
        }, ct).ConfigureAwait(false);
    }

    private static HttpRequestSpec Form(string url, IEnumerable<KeyValuePair<string, string>> fields, IReadOnlyDictionary<string, string>? headers)
    {
        var h = new Dictionary<string, string>(headers ?? new Dictionary<string, string>()) { ["Accept"] = "application/json" };
        return HttpRequestSpec.PostForm(url, fields.OrderBy(f => f.Key, StringComparer.Ordinal), h);
    }
}
