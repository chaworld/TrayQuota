using System.Globalization;
using System.Text.Json.Nodes;
using OpenUsage.Core.Models;
using OpenUsage.Core.Net;
using OpenUsage.Core.Providers.Grok;

namespace OpenUsage.Core.Providers.Zai;

/// A banked Z.ai reset refills one window: the five-hour Session or the Weekly.
internal enum ZaiResetWindow { FiveHour, Week }

/// One available reset record. Only its count and expiry are shown (spending a reset is a non-goal).
internal sealed record ZaiReset(ZaiResetWindow Window, long RecordId, DateTimeOffset ExpiresAt, string GrantType);

/// Port of upstream ZAIResetsMapper (reading and display only).
internal static class ZaiResets
{
    private static readonly (ZaiResetWindow Window, string ListKey)[] Windows =
        [(ZaiResetWindow.FiveHour, "fiveHourResets"), (ZaiResetWindow.Week, "weekResets")];

    /// The available, unexpired resets of both windows, earliest first.
    public static List<ZaiReset> Resets(HttpResult response, DateTimeOffset now)
    {
        var root = ParseKit.Object(response);
        if (root == null || ParseKit.Bool(root["success"]) == false || root["data"] is not JsonObject data) throw ProviderException.Invalid();
        var resets = new List<ZaiReset>();
        foreach (var (window, listKey) in Windows)
        {
            if (data[listKey] is not { } records) continue;
            if (records is not JsonArray array) throw ProviderException.Invalid();
            foreach (var node in array)
            {
                if (node is not JsonObject record) throw ProviderException.Invalid();
                if (ParseKit.Bool(record["available"]) != true) continue;
                if (record["recordId"] is not JsonValue idValue || !idValue.TryGetValue<long>(out var id) ||
                    Expiry(ParseKit.Str(record["expireTime"])) is not { } expiresAt ||
                    ParseKit.NilIfEmpty(ParseKit.Str(record["grantType"])) is not { } grantType)
                    throw ProviderException.Invalid();
                if (expiresAt > now) resets.Add(new ZaiReset(window, id, expiresAt, grantType));
            }
        }
        return resets.OrderBy(r => r.ExpiresAt).ThenBy(r => r.RecordId).ToList();
    }

    public static ValuesLine Line(IReadOnlyList<ZaiReset> resets) =>
        new("Rate Limit Resets", [new MetricValue(resets.Count, MetricKind.Count, "available")], resets.Select(r => r.ExpiresAt).ToList());

    /// Z.ai writes expiries as `yyyy-MM-dd HH:mm:ss` in its own time zone, UTC+8.
    public static DateTimeOffset? Expiry(string? text)
    {
        if (text == null || !DateTime.TryParseExact(text, "yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture, DateTimeStyles.None, out var local))
            return null;
        return new DateTimeOffset(local, TimeSpan.FromHours(8));
    }
}
