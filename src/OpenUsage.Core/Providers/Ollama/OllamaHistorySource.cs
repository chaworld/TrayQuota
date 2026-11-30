using System.Text.Json.Nodes;
using OpenUsage.Core.Net;
using OpenUsage.Core.Providers.Grok;

namespace OpenUsage.Core.Providers.Ollama;

/// Reads Ollama's UTC days in one call: the last 7 days when every due day is among them, else 30
/// (port of upstream OllamaHistorySource). Never throws; a failed read leaves the days unread.
internal sealed class OllamaHistorySource(OllamaUsageClient client, string apiKey, string accountId)
{
    private static readonly (string Field, UsageMeasure Measure)[] Measures =
    [
        ("request_count", UsageMeasure.Requests), ("usage_usd", UsageMeasure.UsageValue), ("input_tokens", UsageMeasure.InputTokens),
        ("cached_input_tokens", UsageMeasure.CacheReadTokens), ("output_tokens", UsageMeasure.OutputTokens),
    ];

    public async Task<Dictionary<DateOnly, UsageDay>> ReadAsync(IReadOnlyList<DateOnly> days, DateTimeOffset asOf, CancellationToken ct)
    {
        var weekAgo = DateOnly.FromDateTime(asOf.UtcDateTime).AddDays(-7);
        HttpResult response;
        try
        {
            response = await client.FetchUsageAsync(apiKey, days.All(d => d >= weekAgo) ? "7d" : "30d", ct).ConfigureAwait(false);
        }
        catch (ProviderException)
        {
            AppLog.Warn($"{accountId} ollama usage history: request failed");
            return new();
        }
        if (!response.IsSuccess)
        {
            AppLog.Warn($"{accountId} ollama usage history: HTTP {response.Status}");
            return new();
        }
        if (Days(response) is not { } read)
        {
            AppLog.Warn($"{accountId} ollama usage history: invalid response");
            return new();
        }
        // The request covered these dates even when Ollama supplied no figures for one of them.
        return days.ToDictionary(d => d, d => read.TryGetValue(d, out var day) ? day : new UsageDay(new UsageTotals()));
    }

    /// Every bucket keyed by its UTC day, or null when any bucket is not one, so a read is never partly used.
    internal static Dictionary<DateOnly, UsageDay>? Days(HttpResult response)
    {
        var root = ParseKit.Object(response);
        if (root == null || ParseKit.Str(root["granularity"]) != "day" || root["buckets"] is not JsonArray buckets) return null;
        var days = new Dictionary<DateOnly, UsageDay>();
        foreach (var raw in buckets)
        {
            if (raw is not JsonObject bucket ||
                ParseKit.IsoDate(ParseKit.Str(bucket["from"])) is not { } from ||
                ParseKit.IsoDate(ParseKit.Str(bucket["until"])) is not { } until) return null;
            var start = from.UtcDateTime;
            if (start.TimeOfDay != TimeSpan.Zero) return null;
            var day = DateOnly.FromDateTime(start);
            if (days.ContainsKey(day) || !(from < until) || until > from.AddDays(1) || Totals(bucket) is not { } totals) return null;
            if (bucket["groups"] is { } rawGroups)
            {
                if (rawGroups is not JsonArray groups) return null;
                var models = new HashSet<string>();
                foreach (var g in groups)
                    if (g is not JsonObject group || ParseKit.NilIfEmpty(ParseKit.Str(group["model"])) is not { } model ||
                        !models.Add(model) || Totals(group) == null) return null;
            }
            days[day] = new UsageDay(totals);
        }
        return days;
    }

    /// Cached input is part of input, so tokens are input plus output. Null without a request count, or
    /// when a figure is not a number of zero or more.
    private static UsageTotals? Totals(JsonObject o)
    {
        var totals = new UsageTotals();
        foreach (var (field, measure) in Measures)
        {
            if (o[field] is not { } raw) continue;
            if (ParseKit.Number(raw) is not { } n || n < 0) return null;
            totals.Values[measure] = n;
        }
        if (totals[UsageMeasure.Requests] == null) return null;
        if (totals[UsageMeasure.InputTokens] is { } input && totals[UsageMeasure.OutputTokens] is { } output)
            totals.Values[UsageMeasure.Tokens] = input + output;
        return totals;
    }
}
