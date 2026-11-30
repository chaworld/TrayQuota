using System.Text.Json.Nodes;
using OpenUsage.Core.Models;
using OpenUsage.Core.Net;
using OpenUsage.Core.Providers.Grok;

namespace OpenUsage.Core.Providers.Ollama;

/// Port of upstream OllamaUsageMapper.
internal static class OllamaUsageMapper
{
    public static List<MetricLine> BalanceLines(HttpResult balance)
    {
        var root = ParseKit.Object(balance);
        if (root?["included"] is not JsonObject included) throw ProviderException.Invalid();

        var lines = new List<MetricLine>();
        if (LegacyLine(included["session"], "Session", ParseKit.SessionMs) is { } session) lines.Add(session);
        if (LegacyLine(included["weekly"], "Weekly", ParseKit.WeekMs) is { } weekly) lines.Add(weekly);
        if (MonthlyLine(included) is { } monthly) lines.Add(monthly);
        if (PurchasedLine(root["purchased"]) is { } purchased) lines.Add(purchased);
        if (lines.Count == 0) throw ProviderException.Invalid();
        return lines;
    }

    /// The account's plan, title-cased for the header badge ("pro" becomes "Pro"), or null. ollama.com
    /// capitalizes its JSON keys (`Plan`); the local server lowercases them, so both spellings are accepted.
    public static string? Plan(HttpResult? account)
    {
        if (account is not { IsSuccess: true }) return null;
        var root = ParseKit.Object(account);
        var text = ParseKit.Str(root?["Plan"] ?? root?["plan"])?.Trim();
        return string.IsNullOrEmpty(text) ? null : ParseKit.Capitalized(text);
    }

    public static string? Email(HttpResult? account)
    {
        if (account is not { IsSuccess: true }) return null;
        var root = ParseKit.Object(account);
        return ParseKit.NilIfEmpty(ParseKit.Str(root?["Email"] ?? root?["email"])?.Trim());
    }

    private static MetricLine? LegacyLine(JsonNode? entry, string label, long periodMs)
    {
        if (entry is not JsonObject o || ParseKit.Number(o["remaining_percent"]) is not { } remaining) return null;
        var resetsAt = ParseKit.IsoDate(ParseKit.Str(o["resets_at"]));
        var used = ParseKit.ClampPercent(100 - remaining);
        return new ProgressLine(label, used, 100, ProgressFormat.Percent, resetsAt, resetsAt == null ? null : periodMs);
    }

    private static MetricLine? MonthlyLine(JsonObject included)
    {
        if (ParseKit.Number(included["allowance_usd"]) is not { } allowance || allowance <= 0 ||
            ParseKit.Number(included["balance_usd"]) is not { } balance) return null;
        var period = included["period"] as JsonObject;
        var from = ParseKit.IsoDate(ParseKit.Str(period?["from"]));
        var until = ParseKit.IsoDate(ParseKit.Str(period?["until"]));
        long? periodMs = from != null && until != null && until > from ? (long)(until.Value - from.Value).TotalMilliseconds : null;
        return new ProgressLine("Monthly", Math.Min(allowance, Math.Max(0, allowance - balance)), allowance,
            ProgressFormat.Dollars, until, periodMs);
    }

    private static MetricLine? PurchasedLine(JsonNode? purchased)
    {
        if (purchased is not JsonObject o || ParseKit.Number(o["balance_usd"]) is not { } balance) return null;
        return new ValuesLine("Purchased Credits", [new MetricValue(Math.Max(0, balance), MetricKind.Dollars)]);
    }
}
