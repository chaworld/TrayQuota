using TrayQuota.Core.Net;

namespace TrayQuota.Core.Providers.Codex;

/// The ChatGPT `wham` requests (port of CodexUsageClient.swift; reset consuming is out of scope).
internal sealed class CodexUsageClient(IHttp http)
{
    public const string UsageUrl = "https://chatgpt.com/backend-api/wham/usage";
    public const string ResetCreditsUrl = "https://chatgpt.com/backend-api/wham/rate-limit-reset-credits";
    public const string ReportsUrl = "https://chatgpt.com/backend-api/wham/";

    public Task<HttpResult> FetchUsageAsync(string accessToken, string? accountId, CancellationToken ct) =>
        http.SendAsync(new HttpRequestSpec("GET", new Uri(UsageUrl), UsageHeaders(accessToken, accountId), TimeoutSec: 10), ct);

    /// One of the daily usage reports the Codex client's Analytics view reads, at `path` under `wham/`.
    public Task<HttpResult> FetchReportAsync(string path, IReadOnlyList<KeyValuePair<string, string>> query, string accessToken, string? accountId, CancellationToken ct)
    {
        var url = ReportsUrl + path;
        if (query.Count > 0)
            url += "?" + string.Join("&", query.Select(kv => Uri.EscapeDataString(kv.Key) + "=" + Uri.EscapeDataString(kv.Value)));
        return http.SendAsync(new HttpRequestSpec("GET", new Uri(url), UsageHeaders(accessToken, accountId), TimeoutSec: 15), ct);
    }

    /// On-demand rate-limit reset credits with each credit's expiry; a separate endpoint from `usage`, whose
    /// `rate_limit_reset_credits` carries only the count. The extra headers mirror the Codex desktop client.
    public Task<HttpResult> FetchResetCreditsAsync(string accessToken, string? accountId, CancellationToken ct)
    {
        var headers = new Dictionary<string, string>(UsageHeaders(accessToken, accountId))
        {
            ["OpenAI-Beta"] = "codex-1",
            ["originator"] = "Codex Desktop",
        };
        return http.SendAsync(new HttpRequestSpec("GET", new Uri(ResetCreditsUrl), headers, TimeoutSec: 10), ct);
    }

    private static Dictionary<string, string> UsageHeaders(string accessToken, string? accountId)
    {
        var headers = new Dictionary<string, string>
        {
            ["Authorization"] = "Bearer " + accessToken,
            ["Accept"] = "application/json",
            ["User-Agent"] = "TrayQuota",
        };
        if (!string.IsNullOrEmpty(accountId)) headers["ChatGPT-Account-Id"] = accountId;
        return headers;
    }
}
