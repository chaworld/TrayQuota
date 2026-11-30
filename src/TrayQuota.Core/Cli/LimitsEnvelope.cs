using System.Globalization;
using System.Text;
using System.Text.Json;
using TrayQuota.Core.Models;
using TrayQuota.Core.Providers;
using TrayQuota.Core.Storage;

namespace TrayQuota.Core.Cli;

/// Port of LimitsEnvelope.swift: openusage.limits.v2 JSON, keys sorted, compact.
public static class LimitsEnvelope
{
    public const string Schema = "openusage.limits.v2";

    public sealed record Entry(Account Account, IReadOnlyList<MetricDescriptor> Descriptors, ProviderSnapshot? Snapshot);

    public static string Iso(DateTimeOffset d) => d.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture);

    public static string Encode(IEnumerable<Entry> entries, DateTimeOffset generatedAt)
    {
        var providers = new SortedDictionary<string, object?>(StringComparer.Ordinal);
        foreach (var e in entries)
        {
            if (e.Snapshot is not { } s) continue;
            var resources = new SortedDictionary<string, object?>(StringComparer.Ordinal);
            foreach (var d in e.Descriptors)
            {
                if (s.Line(d.Label) is not { } line) continue;
                foreach (var r in d.ResourcesOrEmpty)
                    if (Resource(r, line) is { } value) resources[r.Key] = value;
            }
            providers[e.Account.CardId] = Sorted(new()
            {
                ["displayName"] = e.Account.FullName,
                ["plan"] = s.Plan,
                ["fetchedAt"] = Iso(s.RefreshedAt),
                ["expiresAt"] = Iso(s.StaleAt),
                ["stale"] = s.IsStale(generatedAt),
                ["resources"] = resources,
            });
        }
        var envelope = Sorted(new()
        {
            ["schema"] = Schema,
            ["generatedAt"] = Iso(generatedAt),
            ["providers"] = providers,
        });
        using var ms = new MemoryStream();
        using (var w = new Utf8JsonWriter(ms, new JsonWriterOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }))
            Write(w, envelope);
        return Encoding.UTF8.GetString(ms.ToArray());
    }

    private static SortedDictionary<string, object?> Sorted(Dictionary<string, object?> d)
    {
        var s = new SortedDictionary<string, object?>(StringComparer.Ordinal);
        foreach (var kv in d) if (kv.Value != null) s[kv.Key] = kv.Value;
        return s;
    }

    private static SortedDictionary<string, object?>? Resource(ResourceSpec r, MetricLine line)
    {
        var o = new Dictionary<string, object?> { ["kind"] = r.Kind == ResourceKind.Balance ? "balance" : "consumption" };
        var unit = ProgressUnit(line) ?? r.Unit;
        switch (line)
        {
            case ProgressLine p when r.Source is ResourceSource.Progress or ResourceSource.ProgressOrValue:
                var limit = Math.Max(0, p.Limit);
                var used = Math.Max(0, p.Used);
                if (r.Kind == ResourceKind.Consumption) o["used"] = used; else o["available"] = used;
                o["limit"] = limit;
                o["remaining"] = Math.Max(0, limit - used);
                if (limit > 0) o["utilization"] = used / limit;
                if (p.ResetsAt is { } reset) o["resetsAt"] = Iso(reset);
                if (p.PeriodDurationMs is { } ms) o["windowSeconds"] = ms / 1000.0;
                break;
            case ValuesLine v when r.Source is ResourceSource.Value or ResourceSource.ProgressOrValue:
                if (r.ValueIn(v.Values) is not { } metric) return null;
                unit = metric.CurrencyCode?.ToLowerInvariant() ?? unit;
                if (r.Kind == ResourceKind.Balance) o["available"] = metric.Number; else o["used"] = metric.Number;
                if (v.Expiries is { Count: > 0 } ex) o["expiresAt"] = ex.OrderBy(x => x).Select(Iso).ToList();
                break;
            default:
                return null;
        }
        o["unit"] = unit;
        return Sorted(o);
    }

    private static string? ProgressUnit(MetricLine line)
    {
        if (line is not ProgressLine p) return null;
        return p.Format.Kind switch
        {
            FormatKind.Percent => "percent",
            FormatKind.Dollars => "usd",
            FormatKind.Currency => (p.Format.CurrencyCode ?? "usd").ToLowerInvariant(),
            _ => string.IsNullOrWhiteSpace(p.Format.Suffix) ? null : p.Format.Suffix.Trim(),
        };
    }

    private static void Write(Utf8JsonWriter w, object? v)
    {
        switch (v)
        {
            case null: w.WriteNullValue(); break;
            case string s: w.WriteStringValue(s); break;
            case bool b: w.WriteBooleanValue(b); break;
            case double d: w.WriteNumberValue(d); break;
            case IDictionary<string, object?> dict:
                w.WriteStartObject();
                foreach (var kv in dict) { w.WritePropertyName(kv.Key); Write(w, kv.Value); }
                w.WriteEndObject();
                break;
            case IEnumerable<string> list:
                w.WriteStartArray();
                foreach (var s in list) w.WriteStringValue(s);
                w.WriteEndArray();
                break;
            default: throw new InvalidOperationException(v.GetType().Name);
        }
    }
}

public sealed record UsageReadResult(string Json, bool HasSnapshots);

public sealed class UnknownProviderException(string token) : Exception($"Unknown provider: {token}")
{
    public string Token { get; } = token;
}

/// Port of UsageReader: accounts + cached snapshots → envelope. Never refreshes or reads a credential.
public static class UsageReader
{
    public static UsageReadResult Read(IReadOnlyList<Account> accounts, IReadOnlyDictionary<string, ProviderSnapshot> snapshots,
        string? providerId, DateTimeOffset now, Func<ProviderKind, IUsageProvider>? providers = null)
    {
        providers ??= ProviderCatalog.Provider;
        var list = accounts.ToList();
        if (providerId?.ToLowerInvariant() is { } token)
        {
            list = list.Where(a => a.CardId == token || a.Kind.Id() == token).ToList();
            if (list.Count == 0) throw new UnknownProviderException(token);
        }
        var entries = list.Select(a => new LimitsEnvelope.Entry(a, providers(a.Kind).Descriptors(a), snapshots.GetValueOrDefault(a.CardId)));
        return new(LimitsEnvelope.Encode(entries, now), list.Any(a => snapshots.ContainsKey(a.CardId)));
    }

    public static UsageReadResult ReadStored(string? providerId, DateTimeOffset now)
    {
        var accounts = JsonFile.Read<List<Account>>(AppPaths.Accounts) ?? [];
        var snapshots = JsonFile.Read<Dictionary<string, ProviderSnapshot>>(AppPaths.Snapshots) ?? new();
        return Read(accounts, snapshots, providerId, now);
    }
}
