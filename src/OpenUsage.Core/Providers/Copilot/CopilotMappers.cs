using System.Globalization;
using System.Text.Json.Nodes;
using OpenUsage.Core.Models;
using OpenUsage.Core.Net;
using OpenUsage.Core.Providers.Cursor;
using static OpenUsage.Core.Providers.Cursor.PortJson;

namespace OpenUsage.Core.Providers.Copilot;

/// Organization-wide Copilot usage from GitHub's org billing: Org Credits counts the AI credits the whole
/// organization used this month (the endpoint reports no allotment, so no percentage), and Org Spend is the
/// dollars billed beyond the included pool. (Port of CopilotOrgBillingMapper.)
public static class CopilotOrgBillingMapper
{
    /// Null for a report that isn't GitHub's shape, so it never shows as zero usage.
    public static List<MetricLine>? UsageLines(HttpResult response)
    {
        if ((response.Json() as JsonObject)?["usageItems"] is not JsonArray items) return null;
        double credits = 0, spend = 0;
        foreach (var node in items)
        {
            if (node is not JsonObject item) return null;
            if (Str(item["product"]) != "Copilot") continue;
            if (Number(item["grossQuantity"]) is not { } quantity || Number(item["netAmount"]) is not { } amount) return null;
            credits += quantity;
            spend += amount;
        }
        return
        [
            new ValuesLine("Org Credits", [new MetricValue(credits, MetricKind.Count, "credits")]),
            new ValuesLine("Org Spend", [new MetricValue(spend, MetricKind.Dollars)]),
        ];
    }
}

/// Port of CopilotUsageMapper (the /copilot_internal/user answer).
public static class CopilotUsageMapper
{
    public const long PeriodMs = MonthMs;

    public static MappedUsage Map(HttpResult response) =>
        Map(response.Json() as JsonObject ?? throw ProviderException.Invalid());

    public static MappedUsage Map(JsonObject body)
    {
        var plan = PlanLabel(body["copilot_plan"]);
        var resetsAt = ParseResetDate(body["quota_reset_date"]) ?? ParseResetDate(body["limited_user_reset_date"]);
        var lines = new List<MetricLine>();

        var snapshots = Obj(body, "quota_snapshots");
        var premium = snapshots?["premium_interactions"];
        var creditsLine = SnapshotLine("Credits", premium, resetsAt);
        if (creditsLine != null)
        {
            lines.Add(creditsLine);
            if (OverageLine(premium) is { } overage) lines.Add(overage);
        }
        if (SnapshotLine("Chat", snapshots?["chat"], resetsAt) is { } chat) lines.Add(chat);
        if (SnapshotLine("Completions", snapshots?["completions"], resetsAt) is { } completions) lines.Add(completions);

        if (lines.Count == 0)
        {
            var limited = Obj(body, "limited_user_quotas");
            var monthly = Obj(body, "monthly_quotas");
            if (LimitedLine("Chat", limited?["chat"], monthly?["chat"], resetsAt) is { } c) lines.Add(c);
            if (LimitedLine("Completions", limited?["completions"], monthly?["completions"], resetsAt) is { } p) lines.Add(p);
        }

        if (lines.Count == 0)
        {
            if (LooseBool(body["token_based_billing"]) != true)
                throw ProviderException.Unavailable("Copilot usage data is unavailable for this account.");
            return new MappedUsage(plan, PersonalCreditsLines(premium));
        }
        return new MappedUsage(plan, lines);
    }

    private static MetricLine? SnapshotLine(string label, JsonNode? raw, DateTimeOffset? resetsAt)
    {
        if (raw is not JsonObject snapshot) return null;
        var entitlement = Number(snapshot["entitlement"]);
        var remaining = Number(snapshot["remaining"]);
        // Unlimited: the explicit flag, or GitHub's -1 sentinel on entitlement/remaining. Suppress.
        if (LooseBool(snapshot["unlimited"]) == true || entitlement == -1 || remaining == -1) return null;
        if (entitlement == 0) return null;
        double usedPercent;
        if (Number(snapshot["percent_remaining"]) is { } percentRemaining) usedPercent = ClampPercent(100 - percentRemaining);
        else if (entitlement is { } e && e > 0 && remaining is { } r) usedPercent = ClampPercent(100 - r / e * 100);
        else return null;
        return Percent(label, usedPercent, resetsAt, PeriodMs);
    }

    private static List<MetricLine> PersonalCreditsLines(JsonNode? raw) =>
        raw is JsonObject snapshot && Number(snapshot["credits_used"]) is { } used && used > 0
            ? [new ValuesLine("Credits", [new MetricValue(used, MetricKind.Count)])]
            : [];

    private static MetricLine? OverageLine(JsonNode? raw)
    {
        if (raw is not JsonObject snapshot || LooseBool(snapshot["overage_permitted"]) != true) return null;
        var overage = Math.Max(0, Number(snapshot["overage_count"]) ?? 0);
        return new ValuesLine("Extra Usage", [new MetricValue(overage, MetricKind.Count)]);
    }

    private static MetricLine? LimitedLine(string label, JsonNode? remaining, JsonNode? total, DateTimeOffset? resetsAt)
    {
        if (Number(total) is not { } t || t <= 0 || Number(remaining) is not { } r) return null;
        var used = Math.Max(0, t - r);
        return Percent(label, ClampPercent(used / t * 100), resetsAt, PeriodMs);
    }

    private static string? PlanLabel(JsonNode? value)
    {
        var raw = Str(value)?.Trim();
        return string.IsNullOrEmpty(raw) ? null : TitleCased(raw, c => c is '_' or ' ' or '-', lowercasingTail: true);
    }

    private static DateTimeOffset? ParseResetDate(JsonNode? value)
    {
        var raw = Str(value)?.Trim();
        if (string.IsNullOrEmpty(raw)) return null;
        if (IsoDate(raw) is { } d && raw.Contains(':')) return d;
        return DateTimeOffset.TryParseExact(raw, "yyyy-MM-dd", CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var day) ? day : null;
    }
}
