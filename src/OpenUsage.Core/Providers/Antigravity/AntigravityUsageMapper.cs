using System.Text.Json.Nodes;
using OpenUsage.Core.Models;
using OpenUsage.Core.Providers.Claude;

namespace OpenUsage.Core.Providers.Antigravity;

/// Port of AntigravityUsageMapper.swift (quota summaries and the loadCodeAssist plan).
internal static class AntigravityUsageMapper
{
    public const string SessionLabel = "Session";
    public const string WeeklyLabel = "Weekly";
    public const string ArgonWeeklyLabel = "Argon Weekly";
    public const string ClaudeLabel = "Claude";
    public const string ClaudeWeeklyLabel = "Claude Weekly";

    private const long SessionMs = 5L * 60 * 60 * 1000;
    private const long WeekMs = 7L * 24 * 60 * 60 * 1000;
    private const string ArgonGroupName = "Gemini 4 Argon";

    private static readonly (string BucketId, string Label, long PeriodMs)[] SummaryBuckets =
    [
        ("gemini-5h", SessionLabel, SessionMs),
        ("gemini-weekly", WeeklyLabel, WeekMs),
        ("3p-5h", ClaudeLabel, SessionMs),
        ("3p-weekly", ClaudeWeeklyLabel, WeekMs),
    ];

    private sealed record Bucket(string? BucketId, double? RemainingFraction, string? ResetTime, string? Window, bool? Disabled, bool InvalidDisabledFlag);

    private sealed record Group(string? DisplayName, List<Bucket>? Buckets);

    public static List<MetricLine>? ParseQuotaSummaries(IEnumerable<byte[]> bodies)
    {
        var groupLists = bodies.Select(b => SummaryGroups(b) ?? Warn<List<Group>>("quota summary response has no decodable groups; treating as not-a-summary"))
            .Where(g => g != null).Select(g => g!).ToList();
        if (groupLists.Count == 0) return null;

        var pooled = new Dictionary<string, (double Fraction, DateTimeOffset? ResetTime)>();
        foreach (var bucket in groupLists.SelectMany(g => g).Where(g => g.DisplayName != ArgonGroupName).SelectMany(g => g.Buckets ?? []))
        {
            if (bucket.BucketId is not { } id || !SummaryBuckets.Any(s => s.BucketId == id))
            {
                AppLog.Warn("antigravity quota summary: skipping an unrecognized bucket id");
                continue;
            }
            if (pooled.ContainsKey(id)) continue;
            if (bucket.RemainingFraction is not { } fraction || !double.IsFinite(fraction))
            {
                AppLog.Warn($"antigravity quota summary: bucket '{id}' has no usable remainingFraction; dropping its line");
                continue;
            }
            pooled[id] = (fraction, ProviderJson.Iso(bucket.ResetTime));
        }

        var lines = new List<MetricLine>();
        foreach (var spec in SummaryBuckets)
            if (pooled.TryGetValue(spec.BucketId, out var entry))
                lines.Add(Line(spec.Label, entry.Fraction, entry.ResetTime, spec.PeriodMs));
        if (groupLists.Select(ArgonWeeklyLine).FirstOrDefault(l => l != null) is { } argon)
        {
            var index = lines.FindIndex(l => l.Label is ClaudeLabel or ClaudeWeeklyLabel);
            lines.Insert(index < 0 ? lines.Count : index, argon);
        }
        return lines;
    }

    private static T? Warn<T>(string message) where T : class
    {
        AppLog.Warn("antigravity " + message);
        return null;
    }

    private static MetricLine? ArgonWeeklyLine(List<Group> groups)
    {
        var argonGroups = groups.Where(g => g.DisplayName == ArgonGroupName).ToList();
        if (argonGroups.Count == 0) return null;
        var buckets = argonGroups.SelectMany(g => g.Buckets ?? []).ToList();
        var weekly = buckets.Where(b => b.Window == "weekly").ToList();
        if (weekly.Count != 1 || weekly[0].BucketId is not { Length: > 0 } id || SummaryBuckets.Any(s => s.BucketId == id))
        {
            AppLog.Warn("antigravity Argon quota group has no unambiguous separate weekly bucket; dropping its line");
            return null;
        }
        var bucket = weekly[0];
        if (bucket.InvalidDisabledFlag)
        {
            AppLog.Warn("antigravity Argon weekly quota has an unusable disabled flag; dropping its line");
            return null;
        }
        if (bucket.Disabled == true) return null;
        if (bucket.RemainingFraction is not { } fraction || !double.IsFinite(fraction))
        {
            AppLog.Warn("antigravity Argon weekly quota has no usable remainingFraction; dropping its line");
            return null;
        }
        return Line(ArgonWeeklyLabel, fraction, ProviderJson.Iso(bucket.ResetTime), WeekMs);
    }

    /// Whether the shared (non-Argon) groups carry a usable fraction for every summary bucket.
    public static bool IsCompleteSummary(byte[] data)
    {
        if (SummaryGroups(data) is not { } groups) return false;
        var usable = groups.Where(g => g.DisplayName != ArgonGroupName).SelectMany(g => g.Buckets ?? [])
            .Where(b => b.RemainingFraction is { } f && double.IsFinite(f) && b.BucketId != null)
            .Select(b => b.BucketId!).ToHashSet();
        return SummaryBuckets.All(s => usable.Contains(s.BucketId));
    }

    /// Decodes `{response:{groups}}` or `{groups}`; null when the body isn't a quota summary.
    private static List<Group>? SummaryGroups(byte[] data)
    {
        if (ProviderJson.ParseObject(data) is not { } envelope) return null;
        var response = envelope["response"];
        if (response != null && response is not JsonObject) return null;
        var rootGroups = (response as JsonObject)?["groups"];
        var topGroups = envelope["groups"];
        if (!(rootGroups is null or JsonArray) || !(topGroups is null or JsonArray)) return null;
        var array = (rootGroups ?? topGroups) as JsonArray;
        if (array == null) return null;
        var groups = new List<Group>();
        foreach (var entry in array)
        {
            if (entry is not JsonObject g) return null;
            List<Bucket>? buckets = null;
            if (g["buckets"] is { } b)
            {
                if (b is not JsonArray ba) return null;
                buckets = ba.Select(DecodeBucket).ToList();
            }
            groups.Add(new Group(ProviderJson.Str(g["displayName"]), buckets));
        }
        return groups;
    }

    private static Bucket DecodeBucket(JsonNode? node)
    {
        if (node is not JsonObject o) return new Bucket(null, null, null, null, null, false);
        double? fraction = o["remainingFraction"] is JsonValue v && v.TryGetValue<double>(out var d) ? d : null;
        var disabledNode = o["disabled"];
        var disabled = ProviderJson.Bool(disabledNode);
        return new Bucket(ProviderJson.Str(o["bucketId"]), fraction, ProviderJson.Str(o["resetTime"]), ProviderJson.Str(o["window"]),
            disabled, disabledNode != null && disabled == null);
    }

    private static readonly Dictionary<string, string> PaidTierPlans = new()
    {
        ["g1-pro-tier"] = "Google AI Pro",
        ["g1-ultra-tier"] = "Google AI Ultra",
        ["g1-ultra-lite-tier"] = "Google AI Ultra Lite",
    };

    private sealed record LoadEnvelope(string? Project, (string? Id, string? Name)? CurrentTier, (string? Id, string? Name)? PaidTier);

    /// Null when the body doesn't decode, like Swift's strict Codable.
    private static LoadEnvelope? DecodeLoad(byte[] data)
    {
        if (ProviderJson.ParseObject(data) is not { } o) return null;
        if (o["cloudaicompanionProject"] is { } p && ProviderJson.Str(p) == null) return null;
        (string?, string?)? Tier(JsonNode? n, out bool bad)
        {
            bad = false;
            if (n == null) return null;
            if (n is not JsonObject t || (t["id"] != null && ProviderJson.Str(t["id"]) == null) || (t["name"] != null && ProviderJson.Str(t["name"]) == null))
            {
                bad = true;
                return null;
            }
            return (ProviderJson.Str(t["id"]), ProviderJson.Str(t["name"]));
        }
        var current = Tier(o["currentTier"], out var badCurrent);
        var paid = Tier(o["paidTier"], out var badPaid);
        return badCurrent || badPaid ? null : new LoadEnvelope(ProviderJson.Str(o["cloudaicompanionProject"]), current, paid);
    }

    public static string? ParsePlan(byte[] data)
    {
        if (DecodeLoad(data) is not { } e) return null;
        if (e.PaidTier?.Id is { } id && PaidTierPlans.TryGetValue(id, out var plan)) return plan;
        return FormatPlan(e.PaidTier?.Name ?? e.CurrentTier?.Name);
    }

    public static string? ParseProject(byte[] data) =>
        DecodeLoad(data)?.Project is { Length: > 0 } p ? p : null;

    public static ProgressLine Line(string pool, double fraction, DateTimeOffset? resetTime, long periodMs)
    {
        var clamped = Math.Max(0, Math.Min(1, fraction));
        return new ProgressLine(pool, (1 - clamped) * 100, 100, ProgressFormat.Percent, resetTime, periodMs);
    }

    public static string? FormatPlan(string? raw)
    {
        var trimmed = raw?.Trim();
        if (string.IsNullOrEmpty(trimmed)) return null;
        foreach (var tier in new[] { "Ultra Lite", "Ultra", "Pro" })
            if (trimmed.Contains(tier, StringComparison.OrdinalIgnoreCase)) return $"Google AI {tier}";
        return ProviderJson.TitleCased(trimmed, char.IsWhiteSpace);
    }
}
