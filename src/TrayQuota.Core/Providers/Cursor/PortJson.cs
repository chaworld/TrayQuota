using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using TrayQuota.Core.Models;
using TrayQuota.Core.Net;

namespace TrayQuota.Core.Providers.Cursor;

/// What a mapper produced before it becomes a snapshot. LineTitles renames a row (Cursor's "Team Spend");
/// the snapshot model has no per-line titles yet, so it is carried here only.
public sealed record MappedUsage(string? Plan, List<MetricLine> Lines, string? Notice = null, Dictionary<string, string>? LineTitles = null);

public sealed record OAuthTokenAnswer(string AccessToken, string? RefreshToken, double? ExpiresIn);

/// Permissive JSON reads shared by the ported mappers (port of upstream ProviderParse).
/// Shared by the Cursor, Copilot, Devin and Amp providers.
public static class PortJson
{
    public const long DayMs = 24L * 60 * 60 * 1000;
    public const long WeekMs = 7 * DayMs;
    public const long MonthMs = 30 * DayMs;

    public static JsonObject? Obj(JsonNode? node) => node as JsonObject;
    public static JsonObject? Obj(JsonObject? parent, string key) => parent?[key] as JsonObject;

    public static string? Str(JsonNode? node) =>
        node is JsonValue v && v.GetValueKind() == JsonValueKind.String && v.TryGetValue<string>(out var s) ? s : null;

    /// JSON numbers and numeric strings; never booleans or non-finite values.
    public static double? Number(JsonNode? node)
    {
        if (node is not JsonValue v) return null;
        switch (v.GetValueKind())
        {
            case JsonValueKind.Number:
                return v.TryGetValue<double>(out var d) && double.IsFinite(d) ? d : null;
            case JsonValueKind.String:
                return v.TryGetValue<string>(out var s) &&
                       double.TryParse(s.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var n) && double.IsFinite(n)
                    ? n : null;
            default:
                return null;
        }
    }

    /// A real JSON boolean only (Swift `as? Bool`).
    public static bool? Bool(JsonNode? node)
    {
        if (node is not JsonValue v) return null;
        var kind = v.GetValueKind();
        if (kind == JsonValueKind.True) return true;
        if (kind == JsonValueKind.False) return false;
        return null;
    }

    /// Booleans, 0/1 and "true"/"false" strings (upstream ProviderParse.bool).
    public static bool? LooseBool(JsonNode? node)
    {
        if (Bool(node) is { } b) return b;
        if (node is not JsonValue v) return null;
        if (v.GetValueKind() == JsonValueKind.Number && v.TryGetValue<double>(out var d)) return d != 0;
        return Str(node)?.Trim().ToLowerInvariant() switch { "true" or "1" => true, "false" or "0" => false, _ => null };
    }

    public static double ClampPercent(double value) => double.IsFinite(value) ? Math.Min(Math.Max(value, 0), 100) : 0;

    public static double CentsToDollars(double cents) => Math.Round(cents, MidpointRounding.AwayFromZero) / 100;

    public static string? NilIfEmpty(string? s) => string.IsNullOrEmpty(s) ? null : s;

    public static JsonObject? ParseObject(HttpResult r) => r.Json() as JsonObject;

    public static DateTimeOffset? IsoDate(string? value)
    {
        if (value == null) return null;
        var s = value.Trim();
        if (s.EndsWith(" UTC", StringComparison.Ordinal)) s = s[..^4] + "Z";
        return DateTimeOffset.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var d) ? d.ToUniversalTime() : null;
    }

    public static DateTimeOffset? FromEpochMs(double ms) =>
        Math.Abs(ms) < 253_402_300_799_000d ? DateTimeOffset.UnixEpoch.AddMilliseconds(ms) : null;

    public static DateTimeOffset? FromEpochSeconds(double s) =>
        Math.Abs(s) < 253_402_300_799d ? DateTimeOffset.UnixEpoch.AddSeconds(s) : null;

    public static DateTimeOffset? JwtExpiry(string token) =>
        OAuthResponses.JwtPayload(token) is { } p && Number(p["exp"]) is { } exp ? FromEpochSeconds(exp) : null;

    /// Each separator-split word with its first letter uppercased; the tail is kept unless lowercasingTail.
    public static string TitleCased(string value, Func<char, bool> isSeparator, bool lowercasingTail = false)
    {
        var words = new List<string>();
        var current = new StringBuilder();
        void Flush() { if (current.Length > 0) { words.Add(current.ToString()); current.Clear(); } }
        foreach (var c in value) { if (isSeparator(c)) Flush(); else current.Append(c); }
        Flush();
        return string.Join(" ", words.Select(w =>
            w[..1].ToUpperInvariant() + (lowercasingTail ? w[1..].ToLowerInvariant() : w[1..])));
    }

    public static ProgressLine Percent(string label, double used, DateTimeOffset? resetsAt = null, long? periodMs = null) =>
        new(label, used, 100, ProgressFormat.Percent, resetsAt, periodMs);

    /// A token endpoint's answer to a refresh. Only a refusal of the refresh token itself is an expired
    /// sign-in; an outage, rate limit or malformed answer fails this read like any provider request.
    public static OAuthTokenAnswer ParseRenewal(HttpResult r, ProviderKind kind)
    {
        if (r.Status is 400 or 401 or 403)
        {
            var code = ErrorCode(r);
            if (code is "invalid_grant" or "refresh_token_expired" or "refresh_token_reused" or "refresh_token_invalidated")
            {
                AppLog.Warn($"{kind.Id()} sign-in renewal refused: {code}");
                throw ProviderException.SignInExpired(kind);
            }
        }
        if (!r.IsSuccess)
        {
            if (ProviderException.IsRateLimit(r)) throw ProviderException.RateLimited(ProviderException.RetryAfterOf(r));
            throw ProviderException.Failed(r.Status);
        }
        var j = ParseObject(r);
        var access = Str(j?["access_token"]);
        if (string.IsNullOrEmpty(access)) throw ProviderException.Invalid();
        return new OAuthTokenAnswer(access, NilIfEmpty(Str(j?["refresh_token"])), Number(j?["expires_in"]));
    }

    private static string? ErrorCode(HttpResult r)
    {
        var j = ParseObject(r);
        var error = j?["error"];
        return Str(error) ?? Str(Obj(error)?["code"]) ?? Str(j?["code"]);
    }
}
