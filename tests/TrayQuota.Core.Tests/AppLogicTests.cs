using TrayQuota.Core.Cli;
using TrayQuota.Core.Dashboard;
using TrayQuota.Core.Models;
using TrayQuota.Core.Storage;

namespace TrayQuota.Core.Tests;

/// Tests that point TRAYQUOTA_HOME at a temp folder run one at a time.
[CollectionDefinition("AppHome", DisableParallelization = true)]
public class AppHomeCollection;

public sealed class TempHome : IDisposable
{
    private readonly string? _previous = Environment.GetEnvironmentVariable("TRAYQUOTA_HOME");
    public string Path { get; } = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "trayquota-test-" + Guid.NewGuid().ToString("N"));
    public TempHome() => Environment.SetEnvironmentVariable("TRAYQUOTA_HOME", Path);
    public void Dispose()
    {
        Environment.SetEnvironmentVariable("TRAYQUOTA_HOME", _previous);
        try { Directory.Delete(Path, true); } catch (IOException) { }
    }
}

public class LimitsEnvelopeTests
{
    [Fact]
    public void MatchesTheCliDocExample()
    {
        var account = TestCtx.AccountOf(ProviderKind.Codex, "Work");
        var descriptors = new List<MetricDescriptor>
        {
            MetricDescriptor.Limit("session", "Session"),
            new("credits", "Credits", "Credits", [new ResourceSpec("credits", ResourceKind.Balance, "credits", ResourceSource.Value, MetricKind.Count)]),
            MetricDescriptor.Limit("weekly", "Weekly"),
        };
        var fetched = TestCtx.Now.AddSeconds(-30);
        var snapshot = new ProviderSnapshot(account.CardId, account.FullName, "Pro 200",
        [
            new ProgressLine("Session", 42, 100, ProgressFormat.Percent, new DateTimeOffset(2026, 7, 13, 6, 0, 0, TimeSpan.Zero), 18_000_000),
            new ValuesLine("Credits", [new MetricValue(821, MetricKind.Count)]),
        ], null, fetched);
        var json = LimitsEnvelope.Encode([new(account, descriptors, snapshot)], TestCtx.Now);
        Assert.Equal(
            "{\"generatedAt\":\"2026-07-13T01:40:00.000Z\",\"providers\":{\"codex@1a2b3c4d\":{\"displayName\":\"" + account.FullName + "\"," +
            "\"expiresAt\":\"2026-07-13T01:49:30.000Z\",\"fetchedAt\":\"2026-07-13T01:39:30.000Z\",\"plan\":\"Pro 200\",\"resources\":{" +
            "\"credits\":{\"available\":821,\"kind\":\"balance\",\"unit\":\"credits\"}," +
            "\"session\":{\"kind\":\"consumption\",\"limit\":100,\"remaining\":58,\"resetsAt\":\"2026-07-13T06:00:00.000Z\",\"unit\":\"percent\",\"used\":42,\"utilization\":0.42,\"windowSeconds\":18000}}," +
            "\"stale\":false}},\"schema\":\"openusage.limits.v2\"}", json);
    }

    [Fact]
    public void AnAccountWithoutASnapshotHasNoEntryAndStaleFollowsExpiry()
    {
        var a = TestCtx.AccountOf(ProviderKind.Claude);
        var old = new ProviderSnapshot(a.CardId, a.FullName, null, [new ProgressLine("Session", 1, 100, ProgressFormat.Percent)], null, TestCtx.Now.AddMinutes(-11));
        var json = LimitsEnvelope.Encode([new(a, [MetricDescriptor.Limit("session", "Session")], old)], TestCtx.Now);
        Assert.Contains("\"stale\":true", json);
        Assert.DoesNotContain("\"plan\"", json);
        var empty = LimitsEnvelope.Encode([new(a, [], null)], TestCtx.Now);
        Assert.Contains("\"providers\":{}", empty);
    }
}

[Collection("AppHome")]
public class CliTests
{
    private static (int Code, string Out, string Err) Run(params string[] args)
    {
        var o = new StringWriter();
        var e = new StringWriter();
        var code = TrayQuota.Cli.Program.Run(args, o, e, TestCtx.Now);
        return (code, o.ToString(), e.ToString());
    }

    [Fact]
    public void UnknownProviderExits2()
    {
        using var home = new TempHome();
        var (code, _, err) = Run("foo");
        Assert.Equal(2, code);
        Assert.Contains("Unknown provider: foo", err);
        Assert.Equal(2, Run("--bogus").Code);
        Assert.Equal(2, Run("claude", "codex").Code);
    }

    [Fact]
    public void NothingFetchedExits4AndStillPrintsTheEnvelope()
    {
        using var home = new TempHome();
        var (code, output, _) = Run();
        Assert.Equal(4, code);
        Assert.Contains("\"providers\":{}", output);
        Assert.Contains("openusage.limits.v2", output);
    }

    [Fact]
    public void PrintsCachedUsageFilteredByKind()
    {
        using var home = new TempHome();
        var claude = TestCtx.AccountOf(ProviderKind.Claude);
        var cursor = TestCtx.AccountOf(ProviderKind.Cursor);
        JsonFile.Write(AppPaths.Accounts, new List<Account> { claude, cursor });
        JsonFile.Write(AppPaths.Snapshots, new Dictionary<string, ProviderSnapshot>
        {
            [claude.CardId] = new(claude.CardId, claude.FullName, "Max", [new ProgressLine("Session", 10, 100, ProgressFormat.Percent)], null, TestCtx.Now),
        });
        var (code, output, err) = Run("claude", "--force");
        Assert.Equal(0, code);
        Assert.Contains(claude.CardId, output);
        Assert.DoesNotContain(cursor.CardId, output);
        Assert.Contains("--force does nothing", err);
        Assert.Equal(4, Run("cursor").Code);
        Assert.Equal(0, Run(claude.CardId).Code);
    }

    [Fact]
    public void HelpAndVersionExit0()
    {
        Assert.Equal(0, Run("--help").Code);
        Assert.StartsWith("trayquota", Run("-v").Out);
    }
}

[Collection("AppHome")]
[System.Runtime.Versioning.SupportedOSPlatform("windows")]
public class CredentialVaultTests
{
    [Fact]
    public void RoundTripsWithDpapiAndNeverStoresPlainText()
    {
        using var home = new TempHome();
        var vault = new CredentialVault();
        var id = Guid.NewGuid();
        vault.Save(id, new OAuthCredential(new OAuthTokens("secret-access-token", "secret-refresh", TestCtx.Now, null)));
        var loaded = Assert.IsType<OAuthCredential>(vault.Load(id));
        Assert.Equal("secret-access-token", loaded.Tokens.AccessToken);
        var bytes = File.ReadAllBytes(Path.Combine(AppPaths.Credentials, id.ToString("N") + ".bin"));
        Assert.DoesNotContain("secret-access-token", System.Text.Encoding.UTF8.GetString(bytes));
        vault.Save(id, new ApiKeyCredential("sk-key"));
        Assert.Equal("sk-key", Assert.IsType<ApiKeyCredential>(vault.Load(id)).Key);
        vault.Delete(id);
        Assert.Null(vault.Load(id));
    }
}

public class NotificationEvaluatorTests
{
    private static MetricRow Row(double used) => MetricRow.From("cursor@1a2b3c4d", MetricDescriptor.Limit("session", "Session"),
        new ProviderSnapshot("cursor@1a2b3c4d", "Cursor", null, [new ProgressLine("Session", used, 100, ProgressFormat.Percent)], null, TestCtx.Now),
        DisplayMode.Used, ResetDisplay.Relative, PriorityLimits.Standard)!;

    [Fact]
    public void NotifiesOncePerCrossingAndAgainAfterRecovery()
    {
        var posted = new List<string>();
        var n = new NotificationEvaluator((title, _, _) => { posted.Add(title); return true; });
        void Eval(double used) => n.Evaluate([Row(used)], _ => true, _ => "Cursor", TestCtx.Now);
        Eval(50);          // primes
        Eval(75);          // 25% left → Warning
        Eval(76);
        Assert.Equal(["Warning"], posted);
        Eval(92);          // 8% left → Critical
        Assert.Equal(["Warning", "Critical"], posted);
        Eval(40);
        Eval(75);
        Assert.Equal(["Warning", "Critical", "Warning"], posted);
    }

    [Fact]
    public void AlreadyLowAtLaunchDoesNotNotify()
    {
        var posted = 0;
        var n = new NotificationEvaluator((_, _, _) => { posted++; return true; });
        n.Evaluate([Row(95)], _ => true, _ => "Cursor", TestCtx.Now);
        n.Evaluate([Row(95)], _ => true, _ => "Cursor", TestCtx.Now);
        Assert.Equal(0, posted);
    }

    [Fact]
    public void ASwitchedOffAlertIsNotPosted()
    {
        var posted = 0;
        var n = new NotificationEvaluator((_, _, _) => { posted++; return true; });
        n.Evaluate([Row(10)], _ => false, _ => "Cursor", TestCtx.Now);
        n.Evaluate([Row(80)], _ => false, _ => "Cursor", TestCtx.Now);
        Assert.Equal(0, posted);
    }
}

public class PriorityBoardTests
{
    internal static DashboardAccount AccountWith(ProviderKind kind, params (string Key, double Used)[] rows)
    {
        var a = TestCtx.AccountOf(kind);
        var lines = rows.Select(r => (MetricLine)new ProgressLine(r.Key, r.Used, 100, ProgressFormat.Percent)).ToList();
        var snap = new ProviderSnapshot(a.CardId, a.FullName, null, lines, null, TestCtx.Now);
        var metricRows = rows.Select(r => MetricRow.From(a.CardId, MetricDescriptor.Limit(r.Key, r.Key), snap, DisplayMode.Used, ResetDisplay.Relative, PriorityLimits.Standard)!).ToList();
        return new DashboardAccount(a, snap, metricRows, null, false);
    }

    [Fact]
    public void SortsLowLimitsByWhatIsLeftAndSeparatesUsedUp()
    {
        var acc = AccountWith(ProviderKind.Cursor, ("a", 75), ("b", 95), ("c", 20), ("d", 100));
        var board = PriorityBoard.Make([acc], new HashSet<string>(), null, false, TestCtx.Now);
        Assert.Equal(["b", "a"], board.RunningOut.Select(i => i.Row.Title));
        Assert.Equal(["d"], board.UsedUp.Select(i => i.Row.Title));
        Assert.Equal(BoardSummary.Listed, board.Summary);
    }

    [Fact]
    public void AllClearWhenNothingIsLow()
    {
        var board = PriorityBoard.Make([AccountWith(ProviderKind.Cursor, ("a", 10))], new HashSet<string>(), null, false, TestCtx.Now);
        Assert.Equal(BoardSummary.AllClear, board.Summary);
        Assert.True(board.ShowsClearRow);
    }

    [Fact]
    public void PinnedRowsLeaveAttentionAndAccountsWithoutSnapshotsWait()
    {
        var acc = AccountWith(ProviderKind.Cursor, ("a", 80));
        var waiting = new DashboardAccount(TestCtx.AccountOf(ProviderKind.Claude), null, [], null, true);
        var board = PriorityBoard.Make([acc, waiting], new HashSet<string> { acc.Rows[0].Id }, null, false, TestCtx.Now);
        Assert.Single(board.Pinned);
        Assert.Empty(board.Attention);
        Assert.Single(board.Waiting);
    }
}

public class TrayTextTests
{
    [Fact]
    public void ShowsMaxItemsThenACount()
    {
        var acc = PriorityBoardTests.AccountWith(ProviderKind.Cursor, ("Auto Usage", 71), ("b", 80), ("c", 85), ("d", 90), ("e", 95));
        var board = PriorityBoard.Make([acc], new HashSet<string>(), null, false, TestCtx.Now);
        var tray = TrayContent.Build(board, 3, alwaysShows: false);
        Assert.Equal(3, tray.Items.Count);
        Assert.Equal(2, tray.Overflow);
        Assert.Equal(5, tray.IconPercent);
        Assert.EndsWith("+2 more", tray.Tooltip());
        Assert.Equal(4, tray.Tooltip().Split('\n').Length);
        Assert.Equal("Auto", TrayContent.ShortLabel("Auto Usage"));
    }

    [Fact]
    public void AppIconOnlyShowsNothing()
    {
        var board = PriorityBoard.Make([PriorityBoardTests.AccountWith(ProviderKind.Cursor, ("a", 95))], new HashSet<string>(), null, false, TestCtx.Now);
        var tray = TrayContent.Build(board, 0, false);
        Assert.True(tray.IsEmpty);
        Assert.Null(tray.IconPercent);
        Assert.Equal("TrayQuota", tray.Tooltip());
    }
}
