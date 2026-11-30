using System.Text.Json.Nodes;
using TrayQuota.Core.Models;
using TrayQuota.Core.Net;
using static TrayQuota.Core.Providers.Cursor.PortJson;

namespace TrayQuota.Core.Providers.Cursor;

/// Port of CursorUsageSummaryMapper: request-based and org seats, read from cursor.com's REST endpoints.
public static class CursorSummaryMapper
{
    private sealed record Cycle(DateTimeOffset? ResetsAt, long PeriodMs);

    public static bool HasUsableSummaryPayload(JsonObject summary)
    {
        var start = IsoDate(Str(summary["billingCycleStart"]));
        var end = IsoDate(Str(summary["billingCycleEnd"]));
        if (start is { } s && end is { } e && e > s) return true;
        var individual = Obj(summary, "individualUsage");
        var team = Obj(summary, "teamUsage");
        var plan = Obj(individual, "plan");
        if (new[] { "totalPercentUsed", "autoPercentUsed", "apiPercentUsed" }.Any(k => Number(plan?[k]) != null)) return true;
        return new[] { individual?["onDemand"], individual?["overall"], team?["onDemand"], team?["pooled"] }.Any(UsableDollarBucket);
    }

    public static MappedUsage Map(JsonObject? summary, JsonObject? requestUsage, string? planName, string unavailableMessage)
    {
        var cycle = BillingCycleOf(summary, requestUsage);
        var lines = new List<MetricLine>();
        if (!AppendRequests(requestUsage, cycle, lines)) AppendSummaryTotal(summary, cycle, lines);
        AppendStructuredPercentages(summary, cycle, lines);
        AppendOnDemand(summary, cycle, lines);
        if (lines.Count == 0) throw ProviderException.Unavailable(unavailableMessage);
        return new MappedUsage(CursorUsageMapper.ResolvedPlanLabel(planName, Str(summary?["membershipType"])), lines);
    }

    private static bool AppendRequests(JsonObject? usage, Cycle cycle, List<MetricLine> lines)
    {
        if (Obj(usage, "gpt-4") is not { } requests || Number(requests["maxRequestUsage"]) is not { } limit || limit <= 0) return false;
        var used = Math.Max(0, Number(requests["numRequests"]) ?? Number(requests["numRequestsTotal"]) ?? 0);
        foreach (var label in new[] { "Total usage", "Requests" })
            lines.Add(new ProgressLine(label, used, limit, ProgressFormat.Count("requests"), cycle.ResetsAt, cycle.PeriodMs));
        return true;
    }

    private static void AppendSummaryTotal(JsonObject? summary, Cycle cycle, List<MetricLine> lines)
    {
        var individual = Obj(summary, "individualUsage");
        var team = Obj(summary, "teamUsage");
        var limitType = Str(summary?["limitType"])?.ToLowerInvariant();
        if (limitType == "team" && DollarMeter(team?["pooled"]) is { } teamPool) { AppendDollarProgress(teamPool, "Total usage", cycle, lines); return; }
        if (Number(Obj(individual, "plan")?["totalPercentUsed"]) is { } percent)
        {
            lines.Add(Percent("Total usage", percent, cycle.ResetsAt, cycle.PeriodMs));
            return;
        }
        if (DollarMeter(individual?["overall"]) is { } overall) { AppendDollarProgress(overall, "Total usage", cycle, lines); return; }
        if (DollarMeter(team?["pooled"]) is { } pooled) AppendDollarProgress(pooled, "Total usage", cycle, lines);
    }

    private static void AppendStructuredPercentages(JsonObject? summary, Cycle cycle, List<MetricLine> lines)
    {
        var plan = Obj(Obj(summary, "individualUsage"), "plan");
        foreach (var (key, label) in new[] { ("autoPercentUsed", "Cursor Models"), ("apiPercentUsed", "Other Models") })
            if (Number(plan?[key]) is { } percent) lines.Add(Percent(label, percent, cycle.ResetsAt, cycle.PeriodMs));
    }

    private static void AppendOnDemand(JsonObject? summary, Cycle cycle, List<MetricLine> lines)
    {
        if (AppendOnDemandBucket(Obj(summary, "individualUsage")?["onDemand"], cycle, lines)) return;
        AppendOnDemandBucket(Obj(summary, "teamUsage")?["onDemand"], cycle, lines);
    }

    public static void AppendMissingOnDemand(JsonObject summary, List<MetricLine> lines)
    {
        if (lines.Any(l => l.Label == "On-demand")) return;
        AppendOnDemand(summary, BillingCycleOf(summary, null), lines);
    }

    /// Whether a usable row was emitted. An Enterprise response can include an individual placeholder bucket
    /// (enabled false or a zero limit) beside a valid team bucket, so finding the individual one must not
    /// suppress the fallback.
    private static bool AppendOnDemandBucket(JsonNode? value, Cycle cycle, List<MetricLine> lines)
    {
        if (value is not JsonObject bucket || Bool(bucket["enabled"]) == false) return false;
        if (DollarMeter(bucket) is { } meter) { AppendDollarProgress(meter, "On-demand", cycle, lines); return true; }
        if (Number(bucket["used"]) is { } usedCents && usedCents > 0)
        {
            lines.Add(new ValuesLine("On-demand", [new MetricValue(CentsToDollars(usedCents), MetricKind.Dollars)]));
            return true;
        }
        return false;
    }

    private static (double Used, double Limit)? DollarMeter(JsonNode? value)
    {
        if (value is not JsonObject bucket || Bool(bucket["enabled"]) == false || Number(bucket["limit"]) is not { } limit || limit <= 0)
            return null;
        var reported = Number(bucket["used"]);
        var inferred = Math.Max(0, limit - (Number(bucket["remaining"]) ?? limit));
        var used = reported is { } r && r > 0 ? r : inferred;
        return (Math.Max(0, used), limit);
    }

    private static bool UsableDollarBucket(JsonNode? value) =>
        value is JsonObject bucket && Bool(bucket["enabled"]) != false && (DollarMeter(bucket) != null || (Number(bucket["used"]) ?? 0) > 0);

    private static void AppendDollarProgress((double Used, double Limit) meter, string label, Cycle cycle, List<MetricLine> lines) =>
        lines.Add(new ProgressLine(label, CentsToDollars(meter.Used), CentsToDollars(meter.Limit), ProgressFormat.Dollars,
            cycle.ResetsAt, cycle.PeriodMs));

    private static Cycle BillingCycleOf(JsonObject? summary, JsonObject? requestUsage)
    {
        var start = IsoDate(Str(summary?["billingCycleStart"]));
        var end = IsoDate(Str(summary?["billingCycleEnd"]));
        if (start is { } s && end is { } e && e > s) return new Cycle(e, (long)(e - s).TotalMilliseconds);
        var requestStart = IsoDate(Str(requestUsage?["startOfMonth"]));
        return new Cycle(requestStart?.AddMilliseconds(CursorUsageMapper.BillingPeriodMs), CursorUsageMapper.BillingPeriodMs);
    }
}
