using System.Text.RegularExpressions;
using System.Text.Json.Nodes;
using OpenUsage.Core.Models;
using OpenUsage.Core.Net;

namespace OpenUsage.Core.Providers.Claude;

/// One reset grant of the Rate Limit Resets row.
internal sealed record ClaudeResetGrant(string Id, int ResetsLeft, DateTimeOffset? EndsAt);

/// The login's reset grants (port of ClaudeResetGrantStatus; display only, no claiming).
internal sealed record ClaudeResetGrantStatus(bool Eligible, List<ClaudeResetGrant> Grants)
{
    public const string LineLabel = "Rate Limit Resets";

    public static ClaudeResetGrantStatus? Parse(JsonNode? value)
    {
        if (value is not JsonObject o) return null;
        var grants = new List<ClaudeResetGrant>();
        foreach (var entry in o["grants"] as JsonArray ?? [])
        {
            var g = entry as JsonObject;
            var id = ProviderJson.Str(g?["id"]);
            var left = ProviderJson.Num(g?["resets_left"]) is { } n ? ProviderJson.Int(Math.Floor(n)) : null;
            if (g == null || string.IsNullOrEmpty(id) || left == null)
            {
                AppLog.Warn("claude reset grants block has a malformed grant; ignoring the block");
                return null;
            }
            grants.Add(new ClaudeResetGrant(id, (int)Math.Clamp(left.Value, 0, int.MaxValue), ClaudeUsageMapper.ResetDate(g["ends_at"])));
        }
        return new ClaudeResetGrantStatus(ProviderJson.Bool(o["eligible"]) == true, grants);
    }

    /// Eligible grants with a reset left that haven't expired.
    public IEnumerable<ClaudeResetGrant> Available(DateTimeOffset now) =>
        Eligible ? Grants.Where(g => g.ResetsLeft >= 1 && !(g.EndsAt is { } e && e <= now)) : [];

    public ValuesLine Line(DateTimeOffset now)
    {
        var count = 0;
        var expiries = new List<DateTimeOffset>();
        foreach (var g in Available(now))
        {
            count += g.ResetsLeft;
            if (g.EndsAt is { } e) expiries.AddRange(Enumerable.Repeat(e, g.ResetsLeft));
        }
        expiries.Sort();
        return new ValuesLine(LineLabel, [new MetricValue(count, MetricKind.Count, "available")], expiries);
    }
}

/// Port of ClaudeUsageMapper.swift (usage, plan, reset grants).
internal static class ClaudeUsageMapper
{
    public const long SessionMs = 5L * 60 * 60 * 1000;
    public const long WeekMs = 7L * 24 * 60 * 60 * 1000;

    public static List<MetricLine> MapUsage(HttpResult response)
    {
        var body = RequireJson(response);
        var lines = new List<MetricLine>();
        AppendWindow(body["five_hour"], "Session", SessionMs, lines);
        AppendWindow(body["seven_day"], "Weekly", WeekMs, lines);
        AppendWindow(body["seven_day_sonnet"], "Sonnet", WeekMs, lines);
        AppendScopedWeekly(body["limits"], "Fable", "Fable", lines);
        AppendExtraUsage(body["extra_usage"], lines);
        return lines;
    }

    public static ClaudeResetGrantStatus? MapResetGrants(HttpResult response) =>
        ClaudeResetGrantStatus.Parse(RequireJson(response)["cedar_ember"]);

    private static JsonObject RequireJson(HttpResult response)
    {
        ProviderException.RequireSuccess(response, ProviderKind.Claude);
        return ProviderJson.ParseObject(response.Body) ?? throw ProviderException.Invalid();
    }

    /// Pro, Max, Ultra, Team 5x, Enterprise ... Anthropic renamed Max 5x to Max and Max 20x to Ultra.
    public static string? FormatLivePlan(ClaudeAccountProfile profile)
    {
        if (profile.OrganizationType is not { } type) return null;
        var raw = (type.StartsWith("claude_", StringComparison.Ordinal) ? type["claude_".Length..] : type).Trim();
        if (raw.Length == 0) return null;
        var baseName = ProviderJson.TitleCased(raw, c => c == ' ', lowercaseTail: true);
        var tier = profile.RateLimitTier ?? "";
        if (baseName == "Ultra" || (baseName == "Max" && (tier.Contains("ultra") || tier.Contains("20x")))) return "Ultra";
        if (baseName == "Max") return baseName;
        var m = Regex.Match(tier, @"\d+x");
        return m.Success ? $"{baseName} {m.Value}" : baseName;
    }

    /// Row titles a reading renames, keyed by line label: an Enterprise organization is billed by what it
    /// spends, so its Extra Usage is the whole monthly bill.
    public static IReadOnlyDictionary<string, string> LineTitles(string? plan) =>
        plan?.StartsWith("Enterprise", StringComparison.Ordinal) == true
            ? new Dictionary<string, string> { ["Extra usage spent"] = "Spend" }
            : new Dictionary<string, string>();

    private static void AppendWindow(JsonNode? value, string label, long periodMs, List<MetricLine> lines)
    {
        if (value is not JsonObject o || ProviderJson.Num(o["utilization"]) is not { } used) return;
        lines.Add(new ProgressLine(label, used, 100, ProgressFormat.Percent, ResetDate(o["resets_at"]), periodMs));
    }

    /// A model-scoped weekly limit from the `limits` array: `kind: "weekly_scoped"` with
    /// `scope.model.display_name` naming the model. `percent` is 0-100.
    private static void AppendScopedWeekly(JsonNode? limits, string modelName, string label, List<MetricLine> lines)
    {
        if (limits is not JsonArray array) return;
        foreach (var entry in array)
        {
            if (entry is not JsonObject o || ProviderJson.Str(o["kind"]) != "weekly_scoped") continue;
            var model = (o["scope"] as JsonObject)?["model"] as JsonObject;
            if (ProviderJson.Str(model?["display_name"]) != modelName || ProviderJson.Num(o["percent"]) is not { } used) continue;
            lines.Add(new ProgressLine(label, used, 100, ProgressFormat.Percent, ResetDate(o["resets_at"]), WeekMs));
            return;
        }
    }

    private static void AppendExtraUsage(JsonNode? value, List<MetricLine> lines)
    {
        if (value is not JsonObject o || ProviderJson.Bool(o["is_enabled"]) != true) return;
        var currency = ProviderJson.Str(o["currency"]) ?? "USD";
        var minor = Math.Pow(10, ProviderJson.Num(o["decimal_places"]) ?? 2);
        var used = Math.Round(ProviderJson.Num(o["used_credits"]) ?? 0, MidpointRounding.AwayFromZero) / minor;
        if (ProviderJson.Num(o["monthly_limit"]) is { } limitMinor && limitMinor > 0)
            lines.Add(new ProgressLine("Extra usage spent", used, Math.Round(limitMinor, MidpointRounding.AwayFromZero) / minor, ProgressFormat.Currency(currency)));
        else
            lines.Add(new ValuesLine("Extra usage spent", [new MetricValue(used, MetricKind.Dollars, CurrencyCode: currency)]));
    }

    /// An ISO-8601 string, or epoch seconds/milliseconds.
    public static DateTimeOffset? ResetDate(JsonNode? value)
    {
        if (ProviderJson.Str(value)?.Trim() is { Length: > 0 } text && ProviderJson.Iso(text) is { } date) return date;
        if (ProviderJson.Num(value) is not { } n) return null;
        var ms = Math.Abs(n) < 1e10 ? n * 1000 : n;
        return Math.Abs(ms) < 2.5e14 ? DateTimeOffset.FromUnixTimeMilliseconds((long)ms) : null;
    }
}
