using System.Globalization;
using System.Text.Json.Nodes;
using OpenUsage.Core.Models;
using OpenUsage.Core.Net;
using OpenUsage.Core.Providers.Grok;

namespace OpenUsage.Core.Providers.OpenCode;

/// Port of upstream OpenCodeUsageMapper.
internal static class OpenCodeUsageMapper
{
    /// Distance from exactly one full period within which a zero-usage rolling reset is the untouched-window
    /// placeholder (OpenCode rounds up to whole seconds and HTTP Date headers carry whole seconds).
    public static readonly TimeSpan PlaceholderResetTolerance = TimeSpan.FromSeconds(2);

    public static List<MetricLine> MeterLines(HttpResult response, DateTimeOffset fallbackNow)
    {
        var usage = ParseKit.Object(response)?["usage"] as JsonObject ?? throw ProviderException.Invalid();
        var capturedAt = DateHeader(response) ?? fallbackNow;
        return
        [
            Window(usage["rolling"], "Session", ParseKit.SessionMs, capturedAt, dropsPlaceholderReset: true),
            Window(usage["weekly"], "Weekly", ParseKit.WeekMs, capturedAt),
            Window(usage["monthly"], "Monthly", ParseKit.MonthMs, capturedAt),
        ];
    }

    /// The plan by the names OpenCode's own pages give it.
    public static string Plan(HttpResult goStatus) => ParseKit.Str(ParseKit.Object(goStatus)?["product"]) switch
    {
        "go" => "Go",
        "go-plus" => "Go Plus",
        "go-teams" => "Go Teams",
        _ => throw ProviderException.Invalid(),
    };

    public static string? ErrorType(HttpResult r)
    {
        var type = ParseKit.Str((ParseKit.Object(r)?["error"] as JsonObject)?["type"])?.Trim();
        return string.IsNullOrEmpty(type) ? null : type;
    }

    private static DateTimeOffset? DateHeader(HttpResult r) =>
        r.Header("date") is { } d && DateTimeOffset.TryParse(d.Trim(), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var parsed)
            ? parsed : null;

    /// One window. `dropsPlaceholderReset` is for the rolling session only: with no calls inside the window the
    /// API answers `resetsAt = now + 5h` and re-derives it on every request, so that placeholder is dropped
    /// (the Session row then shows no reset). Weekly and monthly resets exist regardless of usage.
    private static ProgressLine Window(JsonNode? raw, string label, long periodMs, DateTimeOffset capturedAt, bool dropsPlaceholderReset = false)
    {
        if (raw is not JsonObject o || ParseKit.Number(o["percent"]) is not { } percent ||
            ParseKit.IsoDate(ParseKit.Str(o["resetsAt"])) is not { } reportedReset)
            throw ProviderException.Invalid();
        var used = ParseKit.ClampPercent(percent);
        DateTimeOffset? resetsAt = reportedReset;
        if (dropsPlaceholderReset && used == 0)
        {
            var distance = ((reportedReset - capturedAt) - TimeSpan.FromMilliseconds(periodMs)).Duration();
            if (distance <= PlaceholderResetTolerance) resetsAt = null;
        }
        return new ProgressLine(label, used, 100, ProgressFormat.Percent, resetsAt, periodMs);
    }
}
