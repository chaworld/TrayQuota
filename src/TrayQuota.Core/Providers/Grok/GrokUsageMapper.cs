using System.Globalization;
using System.Text.Json.Nodes;
using TrayQuota.Core.Models;
using TrayQuota.Core.Net;

namespace TrayQuota.Core.Providers.Grok;

internal sealed record GrokCreditsConfig(
    string PeriodType, double UsedPercent, DateTimeOffset PeriodStart, DateTimeOffset PeriodEnd, double OnDemandCap)
{
    public long PeriodDurationMs => (long)Math.Round((PeriodEnd - PeriodStart).TotalMilliseconds, MidpointRounding.AwayFromZero);
}

/// Port of upstream GrokCreditsConfigDecoder and GrokUsageMapper.
internal static class GrokUsageMapper
{
    public const string WeeklyPeriodType = "USAGE_PERIOD_TYPE_WEEKLY";

    public static GrokCreditsConfig Decode(HttpResult r)
    {
        var body = ParseKit.Object(r);
        var period = (body?["config"] as JsonObject)?["currentPeriod"] as JsonObject;
        var config = body?["config"] as JsonObject;
        var periodType = ParseKit.Str(period?["type"])?.Trim();
        var start = ParseKit.IsoDate(ParseKit.Str(period?["start"]));
        var end = ParseKit.IsoDate(ParseKit.Str(period?["end"]));
        if (config == null || string.IsNullOrEmpty(periodType) || start == null || end == null || end <= start)
            throw ProviderException.Invalid();

        // proto-JSON omits zero values, so an absent percent is a genuine 0%; a present, non-numeric value is a schema change.
        double percent = 0;
        if (config["creditUsagePercent"] is { } rawPercent)
            percent = ParseKit.Number(rawPercent) ?? throw ProviderException.Invalid();

        double cap = 0;
        if (config["onDemandCap"] is { } rawCap)
        {
            if (rawCap is not JsonObject capObject) throw ProviderException.Invalid();
            var val = capObject["val"] is { } v ? ParseKit.Number(v) : 0;
            if (val is not { } c || !ParseKit.FitsInt(c)) throw ProviderException.Invalid();
            cap = c;
        }
        return new GrokCreditsConfig(periodType, percent, start.Value, end.Value, cap);
    }

    /// The lines and, for a team account, the notice.
    public static (List<MetricLine> Lines, string? Notice) MapCreditsConfig(HttpResult r)
    {
        if (r.Status == 412 &&
            ParseKit.Str(ParseKit.Object(r)?["error"])?.Contains("no personal team", StringComparison.OrdinalIgnoreCase) == true)
            return ([], "Grok team accounts have no personal quota.");
        ProviderException.RequireSuccess(r, ProviderKind.Grok);
        var config = Decode(r);

        var lines = new List<MetricLine>();
        if (config.PeriodType == WeeklyPeriodType)
            lines.Add(new ProgressLine("Weekly limit", ParseKit.ClampPercent(config.UsedPercent), 100, ProgressFormat.Percent,
                config.PeriodEnd, config.PeriodDurationMs));
        if (config.OnDemandCap > 0)
            lines.Add(new BadgeLine("Pay as you go", $"{RowDollars(ParseKit.CentsToDollars(config.OnDemandCap))} cap"));
        return (lines, null);
    }

    public static string? PlanName(HttpResult r)
    {
        if (!r.IsSuccess) return null;
        var plan = ParseKit.Str(ParseKit.Object(r)?["subscription_tier_display"])?.Trim();
        return string.IsNullOrEmpty(plan) ? null : plan;
    }

    /// MetricFormatter.number(.dollars, .row) in en_US: whole dollars without cents, 1,000 and up compact.
    internal static string RowDollars(double value)
    {
        var ci = CultureInfo.GetCultureInfo("en-US");
        if (Math.Abs(value) >= 1000)
        {
            var (scaled, suffix) = Math.Abs(value) switch
            {
                >= 1e12 => (value / 1e12, "T"),
                >= 1e9 => (value / 1e9, "B"),
                >= 1e6 => (value / 1e6, "M"),
                _ => (value / 1e3, "K"),
            };
            return "$" + scaled.ToString("0.#", ci) + suffix;
        }
        var whole = Math.Round(value * 100, MidpointRounding.AwayFromZero) % 100 == 0;
        return value.ToString(whole ? "C0" : "C2", ci);
    }
}
