using System.Text.Json.Nodes;
using OpenUsage.Core.Models;
using OpenUsage.Core.Net;
using static OpenUsage.Core.Providers.Cursor.PortJson;

namespace OpenUsage.Core.Providers.Cursor;

/// What GetCurrentPeriodUsage says about the shape of the plan (port of CursorPlanUsageFacts).
public sealed class CursorPlanUsageFacts
{
    public bool IsEnabled { get; }
    public bool HasPlanUsage { get; }
    public double? Limit { get; }
    public double? TotalPercentUsed { get; }
    public bool HasModelPools { get; }
    public string? SpendLimitType { get; }
    public double PooledLimit { get; }

    public CursorPlanUsageFacts(JsonObject usage)
    {
        IsEnabled = Bool(usage["enabled"]) != false;
        var planUsage = Obj(usage, "planUsage");
        HasPlanUsage = planUsage != null;
        Limit = Number(planUsage?["limit"]);
        TotalPercentUsed = Number(planUsage?["totalPercentUsed"]);
        var auto = Number(planUsage?["autoPercentUsed"]);
        var api = Number(planUsage?["apiPercentUsed"]);
        var spent = Number(planUsage?["totalSpend"]) ?? ((Limit ?? 0) - (Number(planUsage?["remaining"]) ?? Limit ?? 0));
        HasModelPools = auto is { } a && api is { } p && a >= 0 && p >= 0 && (a > 0 || p > 0 || spent == 0);
        var spendLimit = Obj(usage, "spendLimitUsage");
        SpendLimitType = Str(spendLimit?["limitType"])?.ToLowerInvariant();
        PooledLimit = Number(spendLimit?["pooledLimit"]) ?? 0;
    }

    public bool HasLimit => Limit != null;
    public bool HasTotalUsagePercent => TotalPercentUsed != null;
    public bool PlanUsageLimitMissing => HasPlanUsage && !HasLimit;
    public bool PlanUsageUnusable => !HasPlanUsage || (PlanUsageLimitMissing && !HasModelPools);
    public bool IsTeamByShape => SpendLimitType == "team" || PooledLimit > 0;
    public bool ShouldTryGenericRequestFallback => IsEnabled && HasPlanUsage && !HasLimit && !HasTotalUsagePercent && !HasModelPools;
}

/// What an account whose Cursor, X and Grok plans are merged reports in place of credit grants, the Stripe
/// balance and the on-demand spend limit.
public sealed record CursorUnifiedBilling(JsonObject? CreditBalance, JsonObject? UsageStatus);

/// Port of CursorUsageMapper.
public static class CursorUsageMapper
{
    public const long BillingPeriodMs = MonthMs;
    public static readonly HashSet<string> OrgMembershipTypes = ["enterprise", "team"];

    /// Grok Bot is Cursor's "Sand" product, with its own weekly allowance and reset window. Pooled enterprise
    /// accounts and accounts without an included allowance have no separate personal meter.
    public static MetricLine? MapGrokBotUsage(JsonObject usage)
    {
        if (Bool(usage["usesPooledEnterpriseAllowance"]) == true || Bool(usage["hasNonZeroIncludedLimit"]) == false ||
            Bool(usage["includedLimitZero"]) == true || Number(usage["usagePercent"]) is not { } percent || percent < 0)
            return null;
        var reset = IsoDate(Str(usage["nextResetTimestampUtc"]));
        var start = IsoDate(Str(usage["currentPeriodStart"]));
        long periodMs = start is { } s && reset is { } r && r > s ? (long)(r - s).TotalMilliseconds : WeekMs;
        return Percent("Grok Bot usage", ClampPercent(percent), reset, periodMs);
    }

    public static MappedUsage MapUsage(JsonObject usage, string? planName, JsonObject? creditGrants, double stripeBalanceCents,
        CursorUnifiedBilling? unified = null)
    {
        var facts = new CursorPlanUsageFacts(usage);
        if (!facts.IsEnabled || Obj(usage, "planUsage") is not { } planUsage)
            throw ProviderException.Unavailable("No active Cursor subscription.");
        var normalizedPlan = planName?.Trim().ToLowerInvariant() ?? "";
        if (!(facts.HasLimit || facts.HasTotalUsagePercent || facts.HasModelPools))
            throw ProviderException.Unavailable("Total usage limit missing from API response.");

        var lines = new List<MetricLine>();
        var titles = new Dictionary<string, string>();
        if (unified != null) AppendUnifiedCredits(unified.CreditBalance, lines);
        else AppendCredits(creditGrants, stripeBalanceCents, lines);

        var planUsedCents = Number(planUsage["totalSpend"]) ?? ((facts.Limit ?? 0) - (Number(planUsage["remaining"]) ?? 0));
        var computedPercentUsed = facts.Limit is { } lim && lim > 0 ? planUsedCents / lim * 100 : 0;
        var totalUsagePercent = facts.TotalPercentUsed ?? computedPercentUsed;

        var (resetsAt, periodMs) = BillingCycle(usage);
        var spendLimitUsage = Obj(usage, "spendLimitUsage");
        var isTeamAccount = normalizedPlan == "team" || facts.IsTeamByShape;

        if (isTeamAccount && facts.HasModelPools)
        {
            // Modern Teams seats still report the old $20 allowance. Structured pool data wins;
            // never synthesize a total from stale dollars when Cursor omits totalPercentUsed.
            if (facts.TotalPercentUsed is { } p) lines.Add(Percent("Total usage", p, resetsAt, periodMs));
        }
        else if (isTeamAccount)
        {
            if (facts.Limit is { } limitCents)
                lines.Add(new ProgressLine("Total usage", CentsToDollars(planUsedCents), CentsToDollars(limitCents),
                    ProgressFormat.Dollars, resetsAt, periodMs));
            else if (facts.TotalPercentUsed is { } p) lines.Add(Percent("Total usage", p, resetsAt, periodMs));
            else throw ProviderException.Unavailable("Cursor request-based usage data unavailable. Try again later.");
        }
        else lines.Add(Percent("Total usage", totalUsagePercent, resetsAt, periodMs));

        if (unified != null)
        {
            AppendAdditionalUsage(unified.UsageStatus, lines);
            return new MappedUsage(PlanLabel(planName), lines, LineTitles: titles);
        }

        if (Number(planUsage["autoPercentUsed"]) is { } auto) lines.Add(Percent("Cursor Models", auto, resetsAt, periodMs));
        if (Number(planUsage["apiPercentUsed"]) is { } api) lines.Add(Percent("Other Models", api, resetsAt, periodMs));

        if (spendLimitUsage != null)
        {
            var individualLimit = Number(spendLimitUsage["individualLimit"]);
            var hasTeamSpend = facts.IsTeamByShape || (Number(spendLimitUsage["pooledUsed"]) ?? 0) > 0;
            double limit;
            string[] spentKeys;
            string? remainingKey;
            if (individualLimit is { } il)
            {
                limit = il;
                spentKeys = hasTeamSpend ? ["individualUsed"] : ["individualUsed", "totalSpend"];
                remainingKey = "individualRemaining";
            }
            else if (facts.PooledLimit > 0) { limit = facts.PooledLimit; spentKeys = ["pooledUsed"]; remainingKey = "pooledRemaining"; }
            else { limit = 0; spentKeys = ["individualUsed", "pooledUsed", "totalSpend"]; remainingKey = null; }
            var spent = OnDemandSpendCents(
                spentKeys.Select(k => Number(spendLimitUsage[k])).OfType<double>().ToList(), limit,
                remainingKey == null ? null : Number(spendLimitUsage[remainingKey]));
            if (limit > 0)
                lines.Add(new ProgressLine("On-demand", CentsToDollars(spent), CentsToDollars(limit), ProgressFormat.Dollars, resetsAt, periodMs));
            else if (spent > 0)
                lines.Add(new ValuesLine("On-demand", [new MetricValue(CentsToDollars(spent), MetricKind.Dollars)]));
            if (individualLimit == null && facts.IsTeamByShape && (limit > 0 || spent > 0)) titles["On-demand"] = "Team Spend";
        }
        return new MappedUsage(PlanLabel(planName), lines, LineTitles: titles);
    }

    private static double OnDemandSpendCents(List<double> reported, double limit, double? remaining)
    {
        foreach (var r in reported) if (r > 0) return r;
        var inferred = remaining is { } rem ? Math.Max(0, limit - rem) : 0;
        return inferred > 0 ? inferred : reported.Count > 0 ? reported[0] : 0;
    }

    public static (bool ShouldFallback, string Message) ShouldUseRequestBasedFallback(CursorPlanUsageFacts facts, string? planName)
    {
        if (!facts.IsEnabled) return (false, "");
        var normalized = planName?.Trim().ToLowerInvariant() ?? "";
        if (facts.PlanUsageUnusable && !facts.HasTotalUsagePercent && normalized == "enterprise")
            return (true, "Enterprise usage data unavailable. Try again later.");
        if (facts.PlanUsageUnusable && !facts.HasTotalUsagePercent && normalized == "team")
            return (true, "Team request-based usage data unavailable. Try again later.");
        if (facts.PlanUsageUnusable && !facts.HasTotalUsagePercent && normalized.Length == 0 && planName == null)
            return (true, "Cursor request-based usage data unavailable. Try again later.");
        if (facts.IsTeamByShape && facts.PlanUsageLimitMissing && !facts.HasModelPools)
            return (true, "Cursor request-based usage data unavailable. Try again later.");
        return (false, "");
    }

    public static double StripeBalanceCents(JsonObject? body) =>
        Number(body?["customerBalance"]) is { } balance && balance < 0 ? Math.Abs(balance) : 0;

    private static void AppendCredits(JsonObject? grants, double stripeBalanceCents, List<MetricLine> lines)
    {
        var hasGrants = Bool(grants?["hasCreditGrants"]) == true;
        var total = hasGrants ? Number(grants?["totalCents"]) ?? 0 : 0;
        var used = hasGrants ? Number(grants?["usedCents"]) ?? 0 : 0;
        var valid = hasGrants && total > 0;
        var combined = (valid ? total : 0) + stripeBalanceCents;
        var remaining = Math.Max(0, combined - (valid ? used : 0));
        if (grants == null && combined <= 0) return;
        lines.Add(new ValuesLine("Credits", [new MetricValue(CentsToDollars(remaining), MetricKind.Dollars)]));
    }

    /// The dashboard's Credits card. Cursor leaves out a zero balance.
    private static void AppendUnifiedCredits(JsonObject? balance, List<MetricLine> lines)
    {
        if (balance == null) return;
        var remaining = Math.Max(0, Number(balance["usdRemainingCents"]) ?? 0);
        lines.Add(new ValuesLine("Credits", [new MetricValue(CentsToDollars(remaining), MetricKind.Dollars)]));
    }

    /// The dashboard's Additional usage card: this month's spend past the weekly included pool, paid from
    /// credits. Off when Cursor says so or the limit is $0, and has no bar when there is no limit.
    private static void AppendAdditionalUsage(JsonObject? status, List<MetricLine> lines)
    {
        if (status == null || (Str(status["availability"]) ?? "available") != "available" ||
            Obj(status, "monthlyUsage") is not { } monthly || Bool(monthly["additionalUsageOff"]) == true) return;
        var limitCents = Number(monthly["limitCents"]);
        if (limitCents == 0) return;
        var used = CentsToDollars(Math.Max(0, Number(monthly["usedCents"]) ?? 0));
        if (limitCents is not { } limit || limit <= 0)
        {
            lines.Add(new ValuesLine("On-demand", [new MetricValue(used, MetricKind.Dollars)]));
            return;
        }
        var resetsAt = IsoDate(Str(monthly["resetsAt"]));
        var start = IsoDate(Str(monthly["periodStart"]));
        var periodMs = start is { } s && resetsAt is { } r && r > s ? (long)(r - s).TotalMilliseconds : MonthMs;
        lines.Add(new ProgressLine("On-demand", used, CentsToDollars(limit), ProgressFormat.Dollars, resetsAt, periodMs));
    }

    private static (DateTimeOffset? ResetsAt, long PeriodMs) BillingCycle(JsonObject usage)
    {
        var start = Number(usage["billingCycleStart"]);
        var end = Number(usage["billingCycleEnd"]);
        if (start is { } s && end is { } e && e > s && Math.Abs(e - s) < 9.2e18)
            return (FromEpochMs(e), (long)(e - s));
        return (end is { } e2 ? FromEpochMs(e2) : null, BillingPeriodMs);
    }

    public static string? MembershipType(JsonObject? summary) => NormalizedMembership(Str(summary?["membershipType"]));

    /// Badge / display plan. Prefer org billing membership over GetPlanInfo when it still says Pro.
    public static string? ResolvedPlanName(string? planInfoName, string? membershipType)
    {
        var membership = NormalizedMembership(membershipType);
        var planInfo = NilIfEmpty(planInfoName?.Trim());
        if (membership != null && OrgMembershipTypes.Contains(membership) &&
            (planInfo == null || planInfo.ToLowerInvariant() is "pro" or "pro plan"))
            return membership;
        return planInfo ?? membership;
    }

    public static string? ResolvedPlanLabel(string? planInfoName, string? membershipType) =>
        PlanLabel(ResolvedPlanName(planInfoName, membershipType));

    private static string? NormalizedMembership(string? value) => NilIfEmpty(value?.Trim().ToLowerInvariant());

    public static string? PlanLabel(string? value)
    {
        var trimmed = value?.Trim();
        return string.IsNullOrEmpty(trimmed) ? null : TitleCased(trimmed, char.IsWhiteSpace);
    }
}
