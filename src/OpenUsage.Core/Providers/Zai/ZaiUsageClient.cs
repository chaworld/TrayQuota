using OpenUsage.Core.Net;

namespace OpenUsage.Core.Providers.Zai;

/// Port of upstream ZAIUsageClient (the reset "use" call is a non-goal and not ported).
internal sealed class ZaiUsageClient(IHttp http)
{
    public const string SubscriptionUrl = "https://api.z.ai/api/biz/subscription/list";
    public const string QuotaUrl = "https://api.z.ai/api/monitor/usage/quota/limit";
    public const string ResetListUrl = "https://api.z.ai/api/biz/customer-package-reset/list?targetType=PERSONAL";

    public Task<HttpResult> FetchSubscriptionAsync(string apiKey, CancellationToken ct) => GetAsync(SubscriptionUrl, apiKey, ct);
    public Task<HttpResult> FetchQuotaAsync(string apiKey, CancellationToken ct) => GetAsync(QuotaUrl, apiKey, ct);
    public Task<HttpResult> FetchResetsAsync(string apiKey, CancellationToken ct) => GetAsync(ResetListUrl, apiKey, ct);

    private Task<HttpResult> GetAsync(string url, string apiKey, CancellationToken ct) =>
        http.SendAsync(HttpRequestSpec.Get(url,
            new Dictionary<string, string> { ["Authorization"] = $"Bearer {apiKey}", ["Accept"] = "application/json" }), ct);
}
