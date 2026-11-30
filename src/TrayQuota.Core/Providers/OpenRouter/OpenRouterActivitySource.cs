using TrayQuota.Core.Net;
using TrayQuota.Core.Providers.Grok;

namespace TrayQuota.Core.Providers.OpenRouter;

/// Reads a Management key's `/api/v1/activity`, which ends at yesterday, so today is never read: `?date=` when
/// one day is due, else the last 30 finished UTC days, in one call either way (port of OpenRouterActivitySource).
internal sealed class OpenRouterActivitySource(OpenRouterUsageClient client, string apiKey, string accountId)
{
    public async Task<Dictionary<DateOnly, UsageDay>> ReadAsync(IReadOnlyList<DateOnly> due, DateTimeOffset asOf, CancellationToken ct)
    {
        var today = DateOnly.FromDateTime(asOf.UtcDateTime);
        var days = due.Where(d => d < today).ToList();
        if (days.Count == 0) return new();
        HttpResult response;
        try
        {
            response = await client.ActivityAsync(apiKey, days.Count == 1 ? days[0] : null, ct).ConfigureAwait(false);
        }
        catch (ProviderException e)
        {
            AppLog.Warn($"{accountId} openrouter activity request failed: {e.Message}");
            return new();
        }
        if (!response.IsSuccess)
        {
            AppLog.Warn($"{accountId} openrouter activity returned HTTP {response.Status}");
            return new();
        }
        if (OpenRouterUsageMapper.ActivityDays(response) is not { } read)
        {
            AppLog.Warn($"{accountId} openrouter activity response was invalid");
            return new();
        }
        return days.ToDictionary(d => d, d => read.TryGetValue(d, out var day) ? day : OpenRouterUsageMapper.QuietDay());
    }
}
