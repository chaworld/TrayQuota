using System.Globalization;
using System.Text.Json.Nodes;

namespace OpenUsage.Core.Providers.Claude;

/// Permissive JSON reads shared by the Claude, Codex and Antigravity ports (port of upstream ProviderParse).
internal static class ProviderJson
{
    public static JsonObject? ParseObject(byte[] body)
    {
        if (body.Length == 0) return null;
        try { return JsonNode.Parse(body) as JsonObject; }
        catch (System.Text.Json.JsonException) { return null; }
    }

    public static string? Str(JsonNode? n) => n is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;

    public static bool? Bool(JsonNode? n) => n is JsonValue v && v.TryGetValue<bool>(out var b) ? b : null;

    /// A JSON number or a numeric string; never a boolean, never non-finite.
    public static double? Num(JsonNode? n)
    {
        if (n is not JsonValue v) return null;
        if (v.TryGetValue<double>(out var d)) return double.IsFinite(d) ? d : null;
        if (v.TryGetValue<string>(out var s) &&
            double.TryParse(s.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var p) && double.IsFinite(p))
            return p;
        return null;
    }

    public static double? NumOf(string? header) =>
        header != null && double.TryParse(header.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var p) && double.IsFinite(p) ? p : null;

    public static bool? BoolOf(string? header) => header?.Trim().ToLowerInvariant() switch
    {
        "true" or "1" => true,
        "false" or "0" => false,
        _ => null,
    };

    /// `Int(_:)` that gives null instead of trapping outside the Int range.
    public static long? Int(double value) => Math.Abs(value) < 9.2e18 ? (long)value : null;

    public static DateTimeOffset? Iso(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        return DateTimeOffset.TryParse(text.Trim(), CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var d) ? d : null;
    }

    /// Words split on the separator, first letter upper-cased, optionally lower-casing the rest; joined by a space.
    public static string TitleCased(string text, Func<char, bool> isSeparator, bool lowercaseTail = false)
    {
        var words = new List<string>();
        var cur = new System.Text.StringBuilder();
        foreach (var c in text)
        {
            if (isSeparator(c)) { if (cur.Length > 0) { words.Add(cur.ToString()); cur.Clear(); } }
            else cur.Append(c);
        }
        if (cur.Length > 0) words.Add(cur.ToString());
        return string.Join(" ", words.Select(w =>
            char.ToUpperInvariant(w[0]) + (lowercaseTail ? w[1..].ToLowerInvariant() : w[1..])));
    }
}
