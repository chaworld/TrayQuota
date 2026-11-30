using System.Globalization;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using TrayQuota.Core.Models;
using TrayQuota.Core.Net;
using TrayQuota.Core.Providers.Grok;

namespace TrayQuota.Core.Providers.OpenRouter;

/// What `/api/v1/key` says about the key that calls it. A management key cannot run inference, so its own
/// spend is always zero; the account's spend is the sum over the keys `/api/v1/keys` lists.
internal sealed record OpenRouterKey(bool IsManagement, Dictionary<UsageWindow, UsageTotals>? StandardSpend, string? Plan, List<MetricLine> Lines);

/// Port of upstream OpenRouterUsageMapper.
internal static class OpenRouterUsageMapper
{
    private static readonly Regex ActivityDate = new(@"^(\d{4}-\d{2}-\d{2})(?: (?:[01]\d|2[0-3]):[0-5]\d:[0-5]\d)?$", RegexOptions.CultureInvariant);

    /// A UTC day with no activity row.
    public static UsageDay QuietDay() => new(UsageTotals.Zero(UsageMeasure.Spend, UsageMeasure.ByokSpend, UsageMeasure.Tokens,
        UsageMeasure.InputTokens, UsageMeasure.CacheReadTokens, UsageMeasure.OutputTokens, UsageMeasure.ReasoningTokens));

    public static OpenRouterKey Key(HttpResult response, DateTimeOffset now)
    {
        if (DataObject(response) is not { } data || ParseKit.Bool(data["is_management_key"]) is not { } isManagement)
            throw ProviderException.Invalid();
        var plan = ParseKit.Bool(data["is_free_tier"]) is { } free ? (free ? "Free" : "Pay-as-you-go") : null;
        var lines = new[] { KeyLimitLine(data, now), BudgetLine(data, now), FreeRequestsLine(data, now) }.OfType<MetricLine>().ToList();
        return new OpenRouterKey(isManagement, isManagement ? null : Spend(data), plan, lines);
    }

    public static List<MetricLine> CreditsLines(HttpResult response)
    {
        if (DataObject(response) is not { } data ||
            ParseKit.Number(data["total_credits"]) is not { } totalCredits ||
            ParseKit.Number(data["total_usage"]) is not { } totalUsage)
            throw ProviderException.Invalid();
        var balance = Math.Max(0, Math.Max(0, totalCredits) - Math.Max(0, totalUsage));
        return [new ValuesLine("Balance", [new MetricValue(balance, MetricKind.Dollars)])];
    }

    public static List<Dictionary<UsageWindow, UsageTotals>> KeysPage(HttpResult response)
    {
        if (ParseKit.Object(response)?["data"] is not JsonArray keys) throw ProviderException.Invalid();
        return keys.Select(k => k is JsonObject o ? Spend(o) : throw ProviderException.Invalid()).ToList();
    }

    /// `/api/v1/activity`'s rows summed per UTC day; null when any row is malformed.
    public static Dictionary<DateOnly, UsageDay>? ActivityDays(HttpResult response)
    {
        if (ParseKit.Object(response)?["data"] is not JsonArray rows) return null;
        var days = new Dictionary<DateOnly, UsageDay>();
        foreach (var raw in rows)
        {
            if (raw is not JsonObject row ||
                ActivityDate.Match(ParseKit.Str(row["date"]) ?? "") is not { Success: true } m ||
                !DateOnly.TryParseExact(m.Groups[1].Value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date) ||
                ParseKit.Str(row["model"]) == null ||
                ActivityTotals(row) is not { } totals) return null;
            var day = days.TryGetValue(date, out var existing) ? existing : QuietDay();
            days[date] = new UsageDay(day.Totals.Adding(totals));
        }
        return days;
    }

    private static JsonObject? DataObject(HttpResult r) => ParseKit.Object(r)?["data"] as JsonObject;

    /// What a key spent today, this week and this month, with what it spent on BYOK when reported.
    private static Dictionary<UsageWindow, UsageTotals> Spend(JsonObject key)
    {
        var result = new Dictionary<UsageWindow, UsageTotals>();
        foreach (var (window, period) in new[] { (UsageWindow.Today, "daily"), (UsageWindow.ThisWeek, "weekly"), (UsageWindow.ThisMonth, "monthly") })
        {
            if (ParseKit.Number(key[$"usage_{period}"]) is not { } spend) throw ProviderException.Invalid();
            var totals = new UsageTotals();
            totals.Values[UsageMeasure.Spend] = Math.Max(0, spend);
            if (ParseKit.Number(key[$"byok_usage_{period}"]) is { } byok) totals.Values[UsageMeasure.ByokSpend] = Math.Max(0, byok);
            result[window] = totals;
        }
        return result;
    }

    /// Prompt tokens include cached ones and completion tokens include reasoning, so tokens are the two summed
    /// and Input and Output leave out what Cache Read and Reasoning already count.
    private static UsageTotals? ActivityTotals(JsonObject row)
    {
        (UsageMeasure, string)[] fields =
        [
            (UsageMeasure.Spend, "usage"), (UsageMeasure.ByokSpend, "byok_usage_inference"), (UsageMeasure.InputTokens, "prompt_tokens"),
            (UsageMeasure.CacheReadTokens, "cached_tokens"), (UsageMeasure.OutputTokens, "completion_tokens"),
            (UsageMeasure.ReasoningTokens, "reasoning_tokens"),
        ];
        var totals = new UsageTotals();
        foreach (var (measure, field) in fields)
        {
            if (row[field] is not { } value) continue;
            if (ParseKit.Number(value) is not { } n || n < 0) return null;
            totals.Values[measure] = n;
        }
        if (totals[UsageMeasure.Spend] == null || totals[UsageMeasure.InputTokens] is not { } prompt ||
            totals[UsageMeasure.OutputTokens] is not { } completion) return null;
        totals.Values[UsageMeasure.Tokens] = prompt + completion;
        totals.Values[UsageMeasure.InputTokens] = prompt - (totals[UsageMeasure.CacheReadTokens] ?? 0);
        totals.Values[UsageMeasure.OutputTokens] = completion - (totals[UsageMeasure.ReasoningTokens] ?? 0);
        return totals;
    }

    private static MetricLine? KeyLimitLine(JsonObject key, DateTimeOffset now)
    {
        if (ParseKit.Number(key["limit"]) is not { } limit || limit <= 0) return null;
        if (ParseKit.Number(key["limit_remaining"]) is not { } remaining) throw ProviderException.Invalid();
        return Progress("Key Limit", Math.Max(0, limit - Math.Max(0, remaining)), limit, ProgressFormat.Dollars,
            ParseKit.Str(key["limit_reset"]), now);
    }

    /// The budget OpenRouter checks this key's requests against.
    private static MetricLine? BudgetLine(JsonObject key, DateTimeOffset now)
    {
        if (key["effective_budget"] is not JsonObject budget || ParseKit.Number(budget["limit_usd"]) is not { } limit || limit <= 0) return null;
        if (ParseKit.Number(budget["spend_usd"]) is not { } spend) throw ProviderException.Invalid();
        return Progress("Budget", Math.Max(0, spend), limit, ProgressFormat.Dollars, ParseKit.Str(budget["reset_interval"]), now);
    }

    /// The account's free-model requests for the UTC day.
    private static MetricLine? FreeRequestsLine(JsonObject key, DateTimeOffset now)
    {
        if (key["free_model_daily_requests"] is not JsonObject free || ParseKit.Number(free["limit"]) is not { } limit || limit <= 0) return null;
        if (ParseKit.Number(free["used"]) is not { } used) throw ProviderException.Invalid();
        return Progress("Free Requests", Math.Max(0, used), limit, ProgressFormat.Count("requests"), "daily", now);
    }

    private static ProgressLine Progress(string label, double used, double limit, ProgressFormat format, string? period, DateTimeOffset now)
    {
        var window = period == null ? null : ResetWindow(period, now);
        return new ProgressLine(label, used, limit, format, window?.End,
            window is { } w ? (long)(w.End - w.Start).TotalMilliseconds : null);
    }

    /// OpenRouter's days, limits and budgets reset at midnight UTC, and its weeks start on Monday.
    private static (DateTimeOffset Start, DateTimeOffset End)? ResetWindow(string period, DateTimeOffset now)
    {
        var day = new DateTimeOffset(now.UtcDateTime.Date, TimeSpan.Zero);
        switch (period)
        {
            case "daily": return (day, day.AddDays(1));
            case "weekly":
                var monday = day.AddDays(-(((int)day.DayOfWeek + 6) % 7));
                return (monday, monday.AddDays(7));
            case "monthly":
                var first = new DateTimeOffset(day.Year, day.Month, 1, 0, 0, 0, TimeSpan.Zero);
                return (first, first.AddMonths(1));
            default: return null;
        }
    }
}
