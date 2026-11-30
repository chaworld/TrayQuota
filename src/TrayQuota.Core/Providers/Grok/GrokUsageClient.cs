using TrayQuota.Core.Net;

namespace TrayQuota.Core.Providers.Grok;

/// Port of upstream GrokUsageClient.
internal sealed class GrokUsageClient(IHttp http)
{
    public const string SettingsUrl = "https://cli-chat-proxy.grok.com/v1/settings";
    public const string CreditsConfigUrl = "https://cli-chat-proxy.grok.com/v1/billing?format=credits";
    public const string TokenAuthHeader = "xai-grok-cli";

    public Task<HttpResult> FetchCreditsConfigAsync(string accessToken, CancellationToken ct) =>
        http.SendAsync(new HttpRequestSpec("GET", new Uri(CreditsConfigUrl), AuthHeaders(accessToken), TimeoutSec: 10), ct);

    public Task<HttpResult> FetchSettingsAsync(string accessToken, CancellationToken ct) =>
        http.SendAsync(new HttpRequestSpec("GET", new Uri(SettingsUrl), AuthHeaders(accessToken), TimeoutSec: 10), ct);

    private static Dictionary<string, string> AuthHeaders(string accessToken) => new()
    {
        ["Authorization"] = $"Bearer {accessToken.Trim()}",
        ["X-XAI-Token-Auth"] = TokenAuthHeader,
        ["Accept"] = "application/json",
        ["User-Agent"] = "TrayQuota",
    };
}
