using System.Globalization;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using OpenUsage.Core.Net;

namespace OpenUsage.Core.Providers.Grok;

/// Parsing helpers shared by the Grok, Muse, OpenCode, Ollama, OpenRouter and Z.ai ports
/// (port of upstream ProviderParse and OpenUsageISO8601).
internal static class ParseKit
{
    public const long SessionMs = 5L * 60 * 60 * 1000;
    public const long DayMs = 24L * 60 * 60 * 1000;
    public const long WeekMs = 7 * DayMs;
    public const long MonthMs = 30 * DayMs;

    public static JsonObject? Object(HttpResult r) => r.Json() as JsonObject;

    public static string? Str(JsonNode? n) =>
        n is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;

    public static bool? Bool(JsonNode? n) =>
        n is JsonValue v && v.TryGetValue<bool>(out var b) ? b : null;

    /// JSON numbers and numeric strings; never booleans, never non-finite.
    public static double? Number(JsonNode? n)
    {
        if (n is not JsonValue v) return null;
        if (v.TryGetValue<double>(out var d)) return double.IsFinite(d) ? d : null;
        if (v.TryGetValue<string>(out var s) &&
            double.TryParse(s.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var p) && double.IsFinite(p))
            return p;
        return null;
    }

    /// True when the value fits the range upstream's Int(_:) accepts.
    public static bool FitsInt(double d) => Math.Abs(d) < 9.2233720368547758e18;

    public static double ClampPercent(double v) => double.IsFinite(v) ? Math.Min(Math.Max(v, 0), 100) : 0;

    public static double CentsToDollars(double cents) => Math.Round(cents, MidpointRounding.AwayFromZero) / 100;

    private static readonly Regex IsoShape = new(
        @"^(\d{4}-\d{2}-\d{2})[T ](\d{2}:\d{2}:\d{2})(?:\.(\d+))?(Z|[+-]\d{2}:\d{2})?$", RegexOptions.CultureInvariant);

    /// ISO 8601 with any number of fraction digits, "Z" or an offset (UTC when none), or a trailing " UTC".
    public static DateTimeOffset? IsoDate(string? value)
    {
        if (value == null) return null;
        var s = value.Trim();
        if (s.EndsWith(" UTC", StringComparison.Ordinal)) s = s[..^4] + "Z";
        var m = IsoShape.Match(s);
        if (!m.Success) return null;
        var frac = m.Groups[3].Success ? "." + m.Groups[3].Value.PadRight(3, '0')[..3] : "";
        var zone = m.Groups[4].Success ? m.Groups[4].Value : "Z";
        var normalized = $"{m.Groups[1].Value}T{m.Groups[2].Value}{frac}{zone}";
        return DateTimeOffset.TryParse(normalized, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var d) ? d : null;
    }

    /// A Unix time in ms as a date; null when it's outside the representable range.
    public static DateTimeOffset? FromEpochMs(double ms) =>
        Math.Abs(ms) < 253402300799000d ? DateTimeOffset.FromUnixTimeMilliseconds((long)Math.Round(ms)) : null;

    public static string? NilIfEmpty(string? s) => string.IsNullOrEmpty(s) ? null : s;

    /// Title-cases like Swift's String.capitalized: first letter of each word up, the rest down.
    public static string Capitalized(string s)
    {
        var chars = s.ToCharArray();
        var start = true;
        for (var i = 0; i < chars.Length; i++)
        {
            chars[i] = start ? char.ToUpperInvariant(chars[i]) : char.ToLowerInvariant(chars[i]);
            start = !char.IsLetterOrDigit(chars[i]) && chars[i] != '\'';
        }
        return new string(chars);
    }
}
