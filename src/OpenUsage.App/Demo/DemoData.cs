using OpenUsage.Core.Models;
using OpenUsage.Core.Providers;
using OpenUsage.Core.Storage;

namespace OpenUsage.App.Demo;

/// `--demo`: sample accounts and readings in %TEMP%\openusage-demo, shaped by each provider's real descriptors.
/// Nothing signs in or touches the network.
public static class DemoData
{
    public static string Folder => Path.Combine(Path.GetTempPath(), "openusage-demo");

    private static readonly (ProviderKind Kind, string Label, string? Org)[] Entries =
    [
        (ProviderKind.Claude, "work@example.com", null),
        (ProviderKind.Codex, "Personal", null),
        (ProviderKind.Cursor, "dev@example.com", null),
        (ProviderKind.Copilot, "acme-labs", "acme-labs"),
        (ProviderKind.OpenRouter, "Side Project", null),
        (ProviderKind.Zai, "research@example.com", null),
    ];

    /// Points OPENUSAGE_HOME at a fresh demo folder and writes the accounts and their first readings.
    public static void Prepare()
    {
        if (Directory.Exists(Folder)) Directory.Delete(Folder, recursive: true);
        Directory.CreateDirectory(Folder);
        Environment.SetEnvironmentVariable("OPENUSAGE_HOME", Folder);
        var now = DateTimeOffset.UtcNow;
        var accounts = new List<Account>();
        var snapshots = new Dictionary<string, ProviderSnapshot>();
        var i = 0;
        foreach (var (kind, label, org) in Entries)
        {
            var a = Account.Create(kind, label, org) with { Id = new Guid($"de000000-0000-0000-0000-{i++:x12}") };
            accounts.Add(a);
            snapshots[a.CardId] = Snapshot(a, now);
        }
        JsonFile.Write(AppPaths.Accounts, accounts);
        JsonFile.Write(AppPaths.Snapshots, snapshots);
    }

    private enum Scenario { Healthy, Warning, Critical, BurningFast, UsedUp, UseItOrLoseIt }

    /// Which limit shows which state, so every Priority section has something.
    private static Scenario ScenarioOf(Account a, int position) => (a.Kind, position) switch
    {
        (ProviderKind.Claude, 0) => Scenario.BurningFast,
        (ProviderKind.Claude, 1) => Scenario.Warning,
        (ProviderKind.Codex, 0) => Scenario.Critical,
        (ProviderKind.Codex, 1) => Scenario.UseItOrLoseIt,
        (ProviderKind.Cursor, 0) => Scenario.UsedUp,
        _ => Scenario.Healthy,
    };

    public static ProviderSnapshot Snapshot(Account a, DateTimeOffset now)
    {
        var random = new Random(a.Kind.GetHashCode() * 31 + 7);
        var lines = new List<MetricLine>();
        var position = 0;
        foreach (var d in ProviderCatalog.Provider(a.Kind).Descriptors(a))
        {
            var line = LineFor(d, ScenarioOf(a, position), now, random);
            if (line != null) { lines.Add(line); position++; }
        }
        var plan = a.Kind switch
        {
            ProviderKind.Claude => "Max 20x",
            ProviderKind.Codex => "Pro",
            ProviderKind.Cursor => "Pro+",
            ProviderKind.Copilot => "Business",
            ProviderKind.Zai => "Coding Pro",
            _ => null,
        };
        return new ProviderSnapshot(a.CardId, a.FullName, plan, lines, null, now - TimeSpan.FromSeconds(40));
    }

    private static MetricLine? LineFor(MetricDescriptor d, Scenario scenario, DateTimeOffset now, Random random)
    {
        if (d.IsResetCount)
            return new ValuesLine(d.Label, [new MetricValue(2, MetricKind.Count)], [now.AddDays(3), now.AddDays(12)]);
        if (d.IsTimeRange)
            return new ValuesLine(d.Label, [new MetricValue(Math.Round(random.NextDouble() * 40, 2), d.UnreportedKind)]);
        var resource = d.ResourcesOrEmpty.FirstOrDefault();
        if (resource is { Source: ResourceSource.Value })
        {
            var kind = resource.ValueKind ?? MetricKind.Dollars;
            return new ValuesLine(d.Label, [new MetricValue(Math.Round(5 + random.NextDouble() * 120, 2), kind, resource.ValueLabel)]);
        }
        var unit = resource?.Unit ?? "percent";
        var format = unit switch
        {
            "percent" => ProgressFormat.Percent,
            "usd" => ProgressFormat.Dollars,
            _ => ProgressFormat.Count(unit),
        };
        var limit = format.Kind == FormatKind.Percent ? 100 : format.Kind == FormatKind.Dollars ? 50 : 500;
        var (usedShare, elapsed, period) = scenario switch
        {
            Scenario.Warning => (0.74, 0.8, TimeSpan.FromDays(7)),
            Scenario.Critical => (0.93, 0.85, TimeSpan.FromHours(5)),
            Scenario.BurningFast => (0.55, 0.3, TimeSpan.FromHours(5)),
            Scenario.UsedUp => (1.0, 0.6, TimeSpan.FromDays(30)),
            Scenario.UseItOrLoseIt => (0.2, 0.9, TimeSpan.FromDays(7)),
            _ => (0.1 + random.NextDouble() * 0.4, 0.3 + random.NextDouble() * 0.4, TimeSpan.FromDays(7)),
        };
        var reset = now + TimeSpan.FromTicks((long)(period.Ticks * (1 - elapsed)));
        return new ProgressLine(d.Label, Math.Round(limit * usedShare, 1), limit, format, reset, (long)period.TotalMilliseconds);
    }

    /// Demo reads return a fresh sample instead of calling the provider.
    public static IUsageProvider Provider(ProviderKind kind) => new DemoProvider(ProviderCatalog.Provider(kind));

    private sealed class DemoProvider(IUsageProvider real) : IUsageProvider
    {
        public ProviderKind Kind => real.Kind;
        public IReadOnlyList<MetricDescriptor> Descriptors(Account account) => real.Descriptors(account);
        public async Task<ProviderSnapshot> ReadAsync(ProviderContext ctx, CancellationToken ct)
        {
            await Task.Delay(400, ct);
            return Snapshot(ctx.Account, ctx.Now()) with { RefreshedAt = ctx.Now() };
        }
    }
}
