using System.Text.Json.Nodes;
using TrayQuota.Core.Models;
using TrayQuota.Core.Net;
using TrayQuota.Core.Providers.Claude;

namespace TrayQuota.Core.Providers.Codex;

/// Port of CodexUsageMapper.swift.
internal static class CodexUsageMapper
{
    private sealed record WindowSlot(JsonObject Window, double? Used);

    /// OpenAI sells ChatGPT credits at 4 cents each; the usage API reports only the count.
    private const double CreditUsdRate = 0.04;
    private const long SessionMs = 5L * 60 * 60 * 1000;
    private const long WeekMs = 7L * 24 * 60 * 60 * 1000;

    public static (string? Plan, List<MetricLine> Lines) Map(HttpResult response, JsonObject? resetCredits, DateTimeOffset now)
    {
        ProviderException.RequireSuccess(response, ProviderKind.Codex);
        var body = ProviderJson.ParseObject(response.Body) ?? throw ProviderException.Invalid();
        var lines = new List<MetricLine>();
        lines.AddRange(WindowLines(body["rate_limit"] as JsonObject, "Session", "Weekly",
            ProviderJson.NumOf(response.Header("x-codex-primary-used-percent")),
            ProviderJson.NumOf(response.Header("x-codex-secondary-used-percent")), now));
        lines.AddRange(SparkLines(body, now));

        if (ReadResetCredits(body, resetCredits) is { } resets)
            lines.Add(new ValuesLine("Rate Limit Resets", [new MetricValue(resets.Count, MetricKind.Count, "available")], resets.Expiries));

        if (ReadCreditsRemaining(response, body) is { } remaining && ProviderJson.Int(remaining) != null)
            lines.Add(new ValuesLine("Credits", CreditValues(remaining)));

        if (CreditLimitLine(body) is { } limit) lines.Add(limit);
        return (FormatPlan(ProviderJson.Str(body["plan_type"])), lines);
    }

    /// Codex normally returns the five-hour window as `primary_window` and the weekly one as `secondary_window`,
    /// but can move a sole weekly limit into the primary slot. Each meter takes the window whose explicit
    /// duration is its own; failing that, the window in its own slot when that window's duration is absent or
    /// unfamiliar. A slot known only from its header percent is a window with no fields.
    private static List<MetricLine> WindowLines(JsonObject? rateLimit, string sessionLabel, string weeklyLabel,
        double? primaryHeader, double? secondaryHeader, DateTimeOffset now)
    {
        WindowSlot? Slot(JsonNode? value, double? header)
        {
            var window = value as JsonObject ?? (header == null ? null : new JsonObject());
            return window == null ? null : new WindowSlot(window, ProviderJson.Num(window["used_percent"]) ?? header);
        }
        var slots = new[] { Slot(rateLimit?["primary_window"], primaryHeader), Slot(rateLimit?["secondary_window"], secondaryHeader) };
        var meters = new[] { (Label: sessionLabel, PeriodMs: SessionMs), (Label: weeklyLabel, PeriodMs: WeekMs) };
        var familiar = meters.Select(m => m.PeriodMs).ToArray();
        var lines = new List<MetricLine>();
        for (var i = 0; i < meters.Length; i++)
        {
            var meter = meters[i];
            var exact = slots.FirstOrDefault(s => s != null && PeriodMs(s.Window) == meter.PeriodMs);
            var own = slots[i];
            var fallback = own != null && !(PeriodMs(own.Window) is { } p && familiar.Contains(p)) ? own : null;
            var candidate = exact ?? fallback;
            if (candidate?.Used is not { } used) continue;
            lines.Add(new ProgressLine(meter.Label, used, 100, ProgressFormat.Percent, ResetDate(candidate.Window, now), PeriodMs(candidate.Window) ?? meter.PeriodMs));
        }
        return lines;
    }

    private static List<MetricLine> SparkLines(JsonObject body, DateTimeOffset now)
    {
        if (body["additional_rate_limits"] is not JsonArray raw) return [];
        var spark = raw.OfType<JsonObject>().FirstOrDefault(IsSpark);
        return spark?["rate_limit"] is JsonObject rate ? WindowLines(rate, "Spark", "Spark Weekly", null, null, now) : [];
    }

    private static bool IsSpark(JsonObject entry) =>
        new[] { entry["limit_name"], entry["metered_feature"] }
            .Select(ProviderJson.Str).Where(s => s != null)
            .Any(s => s!.ToLowerInvariant().Contains("spark"));

    private static DateTimeOffset? ResetDate(JsonObject window, DateTimeOffset now)
    {
        if (ProviderJson.Num(window["reset_at"]) is { } at && Math.Abs(at) < 2.5e11) return DateTimeOffset.FromUnixTimeSeconds((long)at);
        if (ProviderJson.Num(window["reset_after_seconds"]) is { } after) return TrayQuota.Core.Net.ServerTime.After(now, after);
        return null;
    }

    private static long? PeriodMs(JsonObject window) =>
        ProviderJson.Num(window["limit_window_seconds"]) is { } s ? ProviderJson.Int(s * 1000) : null;

    public static List<MetricValue> CreditValues(double remaining)
    {
        var credits = Math.Max(0, Math.Floor(remaining));
        return [new MetricValue(credits * CreditUsdRate, MetricKind.Dollars), new MetricValue(credits, MetricKind.Count, "credits")];
    }

    /// The count comes from the usage body of this pass; the dedicated list, read hourly, supplies the count
    /// only when the usage body has none, and its expiry times only while it agrees with the count.
    public static (int Count, List<DateTimeOffset> Expiries)? ReadResetCredits(JsonObject body, JsonObject? dedicatedBody)
    {
        var embedded = body["rate_limit_reset_credits"] as JsonObject;
        var dedicated = dedicatedBody != null && AvailableCount(dedicatedBody) != null ? dedicatedBody : null;
        var count = (embedded == null ? null : AvailableCount(embedded)) ?? (dedicated == null ? null : AvailableCount(dedicated));
        if (count is not { } n) return null;
        if (n <= 0) return (0, []);
        var source = dedicated != null && AvailableCount(dedicated) == n ? dedicated : embedded;
        return (n, source == null ? [] : AvailableExpiries(source));
    }

    private static int? AvailableCount(JsonObject source) =>
        ProviderJson.Num(source["available_count"]) is { } c && c >= 0 && ProviderJson.Int(Math.Floor(c)) is { } i ? (int)Math.Min(i, int.MaxValue) : null;

    private static List<DateTimeOffset> AvailableExpiries(JsonObject source)
    {
        if (source["credits"] is not JsonArray credits || credits.Any(c => c is not JsonObject)) return [];
        return credits.OfType<JsonObject>()
            .Where(c => ProviderJson.Str(c["status"]) is not { } status || status == "available")
            .Select(c => ParseExpiry(c["expires_at"]))
            .Where(d => d != null).Select(d => d!.Value).Order().ToList();
    }

    private static DateTimeOffset? ParseExpiry(JsonNode? value)
    {
        if (ProviderJson.Str(value) is { } s && ProviderJson.Iso(s) is { } date) return date;
        return ProviderJson.Num(value) is { } secs && Math.Abs(secs) < 2.5e11 ? DateTimeOffset.FromUnixTimeSeconds((long)secs) : null;
    }

    /// The credit limit a workspace sets on the member; ChatGPT sends its numbers as decimal strings.
    private static MetricLine? CreditLimitLine(JsonObject body)
    {
        var limit = (body["spend_control"] as JsonObject)?["individual_limit"] as JsonObject;
        if (limit == null || ProviderJson.Num(limit["used"]) is not { } used || used < 0 ||
            ProviderJson.Num(limit["limit"]) is not { } cap || cap < 0) return null;
        DateTimeOffset? resets = ProviderJson.Num(limit["reset_at"]) is { } r && Math.Abs(r) < 2.5e11 ? DateTimeOffset.FromUnixTimeSeconds((long)r) : null;
        return new ProgressLine("Credit Limit", used, cap, ProgressFormat.Count("credits"), resets);
    }

    private static double? ReadCreditsRemaining(HttpResult response, JsonObject body)
    {
        var credits = body["credits"] as JsonObject;
        var has = ProviderJson.Bool(credits?["has_credits"]) ?? ProviderJson.BoolOf(response.Header("x-codex-credits-has-credits"));
        if (has == false) return null;
        return ProviderJson.Num(credits?["balance"]) ?? ProviderJson.NumOf(response.Header("x-codex-credits-balance"));
    }

    public static string? FormatPlan(string? value)
    {
        var raw = value?.Trim();
        if (string.IsNullOrEmpty(raw)) return null;
        return raw.ToLowerInvariant() switch
        {
            "prolite" => "Pro 100",
            "pro" => "Pro 200",
            "promax" => "Pro 500",
            "self_serve_business_prolite" => "Business Premium",
            _ => ProviderJson.TitleCased(raw, c => c == '_'),
        };
    }
}
