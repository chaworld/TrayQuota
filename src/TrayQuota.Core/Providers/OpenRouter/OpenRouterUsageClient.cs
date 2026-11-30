using TrayQuota.Core.Models;
using TrayQuota.Core.Net;
using TrayQuota.Core.Providers.Grok;

namespace TrayQuota.Core.Providers.OpenRouter;

/// Port of upstream OpenRouterUsageClient.
internal sealed class OpenRouterUsageClient(IHttp http)
{
    public const string CreditsUrl = "https://openrouter.ai/api/v1/credits";
    public const string KeyUrl = "https://openrouter.ai/api/v1/key";
    public const string KeysUrl = "https://openrouter.ai/api/v1/keys";
    public const string ActivityUrl = "https://openrouter.ai/api/v1/activity";
    public const int KeysPageSize = 100;
    /// Bounds the page loop should OpenRouter ever ignore `offset`.
    public const int MaxKeysPages = 50;

    public async Task<OpenRouterKey> KeyAsync(string apiKey, DateTimeOffset now, CancellationToken ct) =>
        OpenRouterUsageMapper.Key(await GetAsync(KeyUrl, apiKey, ct).ConfigureAwait(false), now);

    /// Empty for a Management key scoped to one workspace: OpenRouter bills credits per account and refuses
    /// such a key the account's credits with a 403.
    public async Task<List<MetricLine>> CreditsLinesAsync(string apiKey, CancellationToken ct)
    {
        var response = await SendAsync(CreditsUrl, apiKey, ct).ConfigureAwait(false);
        if (response.Status == 403) return [];
        ProviderException.RequireSuccess(response, ProviderKind.OpenRouter, AuthMethod.ApiKey);
        return OpenRouterUsageMapper.CreditsLines(response);
    }

    /// Disabled and expired keys count too: what they spent before they stopped is still this period's spend.
    public async Task<Dictionary<UsageWindow, UsageTotals>> ListedKeysSpendAsync(string apiKey, CancellationToken ct)
    {
        var total = new Dictionary<UsageWindow, UsageTotals>();
        for (var page = 0; page < MaxKeysPages; page++)
        {
            var url = $"{KeysUrl}?include_disabled=true&include_expired=true&offset={page * KeysPageSize}";
            var keys = OpenRouterUsageMapper.KeysPage(await GetAsync(url, apiKey, ct).ConfigureAwait(false));
            foreach (var spend in keys)
                foreach (var (window, totals) in spend)
                    total[window] = total.TryGetValue(window, out var sum) ? sum.Adding(totals) : totals;
            if (keys.Count < KeysPageSize) return total;
        }
        throw ProviderException.Invalid();
    }

    /// One UTC day when `date` is set, else the last 30 finished UTC days.
    public Task<HttpResult> ActivityAsync(string apiKey, DateOnly? date, CancellationToken ct) =>
        SendAsync(ActivityUrl + (date is { } d ? "?date=" + d.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture) : ""), apiKey, ct);

    private async Task<HttpResult> GetAsync(string url, string apiKey, CancellationToken ct)
    {
        var response = await SendAsync(url, apiKey, ct).ConfigureAwait(false);
        ProviderException.RequireSuccess(response, ProviderKind.OpenRouter, AuthMethod.ApiKey);
        return response;
    }

    private Task<HttpResult> SendAsync(string url, string apiKey, CancellationToken ct) =>
        http.SendAsync(HttpRequestSpec.Get(url,
            new Dictionary<string, string> { ["Authorization"] = $"Bearer {apiKey}", ["Accept"] = "application/json" }), ct);
}
