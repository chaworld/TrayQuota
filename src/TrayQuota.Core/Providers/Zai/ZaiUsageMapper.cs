using System.Text.Json.Nodes;
using TrayQuota.Core.Models;
using TrayQuota.Core.Net;
using TrayQuota.Core.Providers.Grok;

namespace TrayQuota.Core.Providers.Zai;

/// Port of upstream ZAIUsageMapper.
internal static class ZaiUsageMapper
{
    public static List<MetricLine> MapQuota(HttpResult response)
    {
        var root = ParseKit.Object(response) ?? throw ProviderException.Invalid();
        var success = ParseKit.Bool(root["success"]);
        if (success == false && ParseKit.Str(root["msg"])?.Contains("coding plan", StringComparison.OrdinalIgnoreCase) == true)
            throw ProviderException.Unavailable("No active GLM Coding Plan. Subscribe at z.ai/subscribe to see usage.");
        if (success == false && ParseKit.Number(root["code"]) == 401)
            throw ProviderException.KeyRejected("Z.ai rejected the API key.");

        JsonObject container = root;
        if (root["data"] is { } data)
            container = data as JsonObject ?? throw ProviderException.Invalid();
        if (container["limits"] is not JsonArray array) throw ProviderException.Invalid();
        var limits = array.Select(n => n as JsonObject ?? throw ProviderException.Invalid()).ToList();
        if (limits.Count == 0) return [];

        var lines = new List<MetricLine>();
        foreach (var entry in limits.Where(e => TypeOf(e) is "CREDIT_LIMIT" or "TOKENS_LIMIT"))
        {
            if (ClassifyTokenWindow(entry) is not { } periodMs) continue;
            lines.Add(PercentLine(entry, periodMs < ParseKit.DayMs ? "Session" : "Weekly", periodMs));
        }
        if (limits.FirstOrDefault(e => ParseKit.Str(e["type"]) == "TIME_LIMIT" || ParseKit.Str(e["name"]) == "TIME_LIMIT") is { } web)
            lines.Add(WebSearchLine(web));
        return lines;
    }

    public static string? PlanName(HttpResult? response)
    {
        if (response is not { IsSuccess: true }) return null;
        var first = (ParseKit.Object(response)?["data"] as JsonArray)?.FirstOrDefault() as JsonObject;
        var name = ParseKit.Str(first?["productName"])?.Trim(' ', '\t');
        return string.IsNullOrEmpty(name) ? null : name;
    }

    /// A limit entry matches by `type` or `name`: Z.ai's payload has used either field across revisions.
    private static string? TypeOf(JsonObject e) => ParseKit.Str(e["type"]) ?? ParseKit.Str(e["name"]);

    /// The window length in ms, or null for a unit this port doesn't know.
    private static long? ClassifyTokenWindow(JsonObject entry)
    {
        if (ParseKit.Number(entry["unit"]) is not { } unit || ParseKit.Number(entry["number"]) is not { } number || number <= 0)
            throw ProviderException.Invalid();
        double unitMs;
        switch (unit)
        {
            case 3: unitMs = 60 * 60 * 1000; break;
            case 4: unitMs = ParseKit.DayMs; break;
            case 6: unitMs = ParseKit.WeekMs; break;
            case 5: unitMs = ParseKit.MonthMs; break;
            default: return null;
        }
        var duration = unitMs * number;
        if (duration < 1 || !ParseKit.FitsInt(duration)) throw ProviderException.Invalid();
        return (long)duration;
    }

    private static ProgressLine PercentLine(JsonObject entry, string label, long periodMs)
    {
        if (ParseKit.Number(entry["percentage"]) is not { } raw) throw ProviderException.Invalid();
        return new ProgressLine(label, ParseKit.ClampPercent(raw), 100, ProgressFormat.Percent, ResetOf(entry), periodMs);
    }

    private static ProgressLine WebSearchLine(JsonObject entry)
    {
        if (ParseKit.Number(entry["currentValue"]) is not { } used || ParseKit.Number(entry["usage"]) is not { } limit ||
            used < 0 || limit < 0) throw ProviderException.Invalid();
        return new ProgressLine("Web Searches", used, limit, ProgressFormat.Count("searches"), ResetOf(entry), ParseKit.MonthMs);
    }

    private static DateTimeOffset? ResetOf(JsonObject entry) =>
        ParseKit.Number(entry["nextResetTime"]) is { } ms ? ParseKit.FromEpochMs(ms) : null;
}
