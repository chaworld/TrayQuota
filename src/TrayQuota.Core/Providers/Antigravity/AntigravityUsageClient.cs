using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json.Nodes;
using TrayQuota.Core.Models;
using TrayQuota.Core.Net;
using TrayQuota.Core.Providers.Claude;

namespace TrayQuota.Core.Providers.Antigravity;

/// The quota read answered 401: the access token was refused, so a renewed sign-in may read it.
internal sealed class TokenRefusedException : Exception;

/// Cloud Code requests (port of AntigravityUsageClient.swift).
internal sealed class AntigravityUsageClient(IHttp http)
{
    public const string UnavailableMessage = "Antigravity usage is temporarily unavailable. Try again shortly.";
    // Plan and project lookups prefer production.
    public static readonly string[] CloudCodeUrls = ["https://cloudcode-pa.googleapis.com", "https://daily-cloudcode-pa.googleapis.com"];
    // Production can return untouched Gemini windows; daily has the active counters.
    public static readonly string[] QuotaSummaryUrls = [CloudCodeUrls[1], CloudCodeUrls[0]];
    public const string LoadCodeAssistPath = "/v1internal:loadCodeAssist";
    public const string QuotaSummaryPath = "/v1internal:retrieveUserQuotaSummary";

    private static readonly byte[] LoadCodeAssistPayload = Encoding.UTF8.GetBytes(
        """{"metadata":{"ideType":"ANTIGRAVITY","platform":"PLATFORM_UNSPECIFIED","pluginType":"GEMINI"}}""");

    /// The hub client identity exposes the separate Argon quota; the IDE identity omits it.
    public static readonly string ClientUserAgent =
        $"antigravity/hub/2.24.0 (aidev_client; os_type=windows; arch={(RuntimeInformation.ProcessArchitecture == Architecture.Arm64 ? "arm64" : "amd64")})";

    /// `loadCodeAssist` with Antigravity's client metadata (without it the plan can't be read). Each base URL is
    /// tried in turn: a 401/403 is an expired sign-in; other non-2xx and transport errors fall through to the
    /// next base and finally "unavailable".
    public async Task<byte[]> LoadCodeAssistAsync(string token, CancellationToken ct)
    {
        foreach (var baseUrl in CloudCodeUrls)
        {
            HttpResult response;
            try { response = await http.SendAsync(CloudCodeRequest(baseUrl + LoadCodeAssistPath, token, LoadCodeAssistPayload), ct).ConfigureAwait(false); }
            catch (ProviderException) { continue; }
            if (ProviderException.IsAuthFailure(response)) throw ProviderException.SignInExpired(ProviderKind.Antigravity);
            if (response.IsSuccess) return response.Body;
        }
        throw ProviderException.Unavailable(UnavailableMessage);
    }

    /// The quota summary bodies: daily first, then production unless daily's answer is already complete.
    public async Task<List<byte[]>> QuotaSummaryAsync(string token, string? project, CancellationToken ct)
    {
        var payload = Encoding.UTF8.GetBytes(project == null ? "{}" : new JsonObject { ["project"] = project }.ToJsonString());
        var responses = new List<HttpResult>();
        ProviderException? transportError = null;
        for (var index = 0; index < QuotaSummaryUrls.Length; index++)
        {
            HttpResult response;
            try { response = await http.SendAsync(CloudCodeRequest(QuotaSummaryUrls[index] + QuotaSummaryPath, token, payload), ct).ConfigureAwait(false); }
            catch (ProviderException e) { transportError = e; continue; }
            responses.Add(response);
            if (index == 0 && response.IsSuccess && AntigravityUsageMapper.IsCompleteSummary(response.Body)) break;
        }
        if (responses.Count == 0 && transportError != null) throw transportError;
        var bodies = responses.Where(r => r.IsSuccess).Select(r => r.Body).ToList();
        if (bodies.Count > 0) return bodies;
        if (responses.Any(r => r.Status == 401)) throw new TokenRefusedException();
        if (responses.Any(RequiresSubscription))
            throw ProviderException.Unavailable(project == null
                ? "Antigravity couldn't find a project with quota access for this account. Try again shortly."
                : "Google reports no Antigravity quota subscription for this project.");
        if (responses.Any(ProviderException.IsAuthFailure)) throw ProviderException.SignInExpired(ProviderKind.Antigravity);
        if (responses.FirstOrDefault(r => r.Status == 429) is { } limited) throw ProviderException.RateLimited(ProviderException.RetryAfterOf(limited));
        throw ProviderException.Unavailable(UnavailableMessage);
    }

    private static bool RequiresSubscription(HttpResult r) =>
        r.Status == 403 &&
        (ProviderJson.ParseObject(r.Body)?["error"] as JsonObject)?["details"] is JsonArray details &&
        details.OfType<JsonObject>().Any(d => ProviderJson.Str(d["reason"]) == "SUBSCRIPTION_REQUIRED");

    private static HttpRequestSpec CloudCodeRequest(string url, string token, byte[] payload) =>
        new("POST", new Uri(url), new Dictionary<string, string>
        {
            ["Accept"] = "application/json",
            ["Content-Type"] = "application/json",
            ["Authorization"] = "Bearer " + token,
            ["User-Agent"] = ClientUserAgent,
        }, payload, 15);
}
