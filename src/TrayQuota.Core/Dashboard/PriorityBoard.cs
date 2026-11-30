using TrayQuota.Core.Models;

namespace TrayQuota.Core.Dashboard;

/// An account's rows as the dashboard shows them, in the user's order.
public sealed record DashboardAccount(Account Account, ProviderSnapshot? Snapshot, IReadOnlyList<MetricRow> Rows, string? Problem, bool Refreshing);

public enum ReasonKind { Low, BurningFast, UsedUp, EmptyBalance, UseItOrLoseIt }
public enum PrioritySection { RunningOut, UsedUp, UseItOrLoseIt }

public sealed record PriorityReason(ReasonKind Kind, Severity Severity, double Remaining = 0, TimeSpan? Runway = null, DateTimeOffset? ResetsAt = null)
{
    public PrioritySection Section => Kind switch
    {
        ReasonKind.Low or ReasonKind.BurningFast => PrioritySection.RunningOut,
        ReasonKind.UsedUp or ReasonKind.EmptyBalance => PrioritySection.UsedUp,
        _ => PrioritySection.UseItOrLoseIt,
    };

    /// Ascending: soonest to run out, then no pace by what's left, then used up by reset, then use-it-or-lose-it.
    public (int Tier, double Closeness) Rank => Kind switch
    {
        ReasonKind.Low when Runway is { } r => (0, r.TotalSeconds),
        ReasonKind.BurningFast => (0, Runway!.Value.TotalSeconds),
        ReasonKind.Low => (1, Remaining),
        ReasonKind.UsedUp => (2, ResetsAt?.ToUnixTimeSeconds() ?? double.PositiveInfinity),
        ReasonKind.EmptyBalance => (2, double.PositiveInfinity),
        _ => (3, ResetsAt!.Value.ToUnixTimeSeconds()),
    };

    public static PriorityReason? For(MetricRow row, DateTimeOffset now, BurningFast? burningFast, bool useItOrLoseIt)
    {
        if (row.Balance?.Number == 0) return new(ReasonKind.EmptyBalance, Severity.Critical);
        if (!row.HasData || !row.IsBounded) return null;
        if (row.MeterState(now) == MeterState.Spent) return new(ReasonKind.UsedUp, Severity.Critical, ResetsAt: row.ResetsAt);
        if (row.Severity != Severity.Normal) return new(ReasonKind.Low, row.Severity, row.RemainingFraction, row.Runway(now));
        if (burningFast?.Contains(row, now) == true && row.Runway(now) is { } runway) return new(ReasonKind.BurningFast, Severity.Normal, Runway: runway);
        if (useItOrLoseIt && NotificationLogic.IsUnusedNearReset(row, now) && row.ResetsAt is { } reset)
            return new(ReasonKind.UseItOrLoseIt, Severity.Normal, ResetsAt: reset);
        return null;
    }
}

public sealed record PriorityItem(Account Account, MetricRow Row, PriorityReason Reason, bool IsPinned)
{
    public string Id => Row.Id;

    public string? RunOutText(DateTimeOffset now)
    {
        if (Reason.Kind != ReasonKind.BurningFast || Row.ResetsAt is not { } reset || Reason.Runway is not { } runway) return null;
        if (runway >= reset - now) return null;
        return Formatters.Duration(now, now + runway) is { } d ? Formatters.L($"Out in {d}", $"{d}後用完") : null;
    }

    public string? ResetsInText(DateTimeOffset now) =>
        Reason.Kind == ReasonKind.UseItOrLoseIt && Reason.ResetsAt is { } r && Formatters.Duration(now, r) is { } d ? Formatters.L($"Resets in {d}", $"{d}後重置") : null;

    public string? UsedUpNote(DateTimeOffset now) => Reason.Kind == ReasonKind.EmptyBalance ? Row.AmountText : Row.ResetText(now);

    /// The note under the amount: run-out time, resets-in, or the reset.
    public string? Note(DateTimeOffset now) => RunOutText(now) ?? ResetsInText(now) ?? (Reason.Section == PrioritySection.UsedUp ? UsedUpNote(now) : Row.ResetText(now));
}

public sealed record PinnedMetric(Account Account, MetricRow Row, PriorityItem? Item);
public sealed record AccountNotice(Account Account, string Message);

public enum BoardSummary { WaitingForUsage, NoReportedLimits, Unavailable, AllClear, Listed }

/// Port of PriorityBoard.swift: the limits that need the user, most urgent first.
public sealed record PriorityBoard(
    IReadOnlyList<PinnedMetric> Pinned,
    IReadOnlyList<PriorityItem> RunningOut,
    IReadOnlyList<PriorityItem> Attention,
    IReadOnlyList<PriorityItem> UsedUp,
    IReadOnlyList<PriorityItem> UseItOrLoseIt,
    IReadOnlyList<AccountNotice> Notices,
    IReadOnlyList<Account> Waiting,
    BoardSummary Summary,
    bool ShowsClearRow)
{
    public static PriorityBoard Make(IReadOnlyList<DashboardAccount> accounts, ISet<string> pinned, BurningFast? burningFast, bool useItOrLoseIt, DateTimeOffset now)
    {
        var lines = accounts.SelectMany(a => a.Rows.Select(r => (a.Account, Row: r))).ToList();
        var readings = lines.Select(l =>
        {
            var isPinned = pinned.Contains(l.Row.Id);
            var reason = PriorityReason.For(l.Row, now, burningFast, useItOrLoseIt);
            var item = reason == null ? null : new PriorityItem(l.Account, l.Row, reason, isPinned);
            return (Pin: isPinned ? new PinnedMetric(l.Account, l.Row, item) : null, Item: item);
        }).ToList();
        var ranked = readings.Select((r, i) => (r.Item, i)).Where(x => x.Item != null)
            .OrderBy(x => x.Item!.Reason.Rank.Tier).ThenBy(x => x.Item!.Reason.Rank.Closeness).ThenBy(x => x.i)
            .Select(x => x.Item!).ToList();

        var waiting = new List<Account>();
        var notices = new List<AccountNotice>();
        foreach (var a in accounts)
        {
            if (a.Problem != null) notices.Add(new(a.Account, a.Problem));
            else if (a.Snapshot == null) waiting.Add(a.Account);
            else if (a.Snapshot.Notice != null) notices.Add(new(a.Account, a.Snapshot.Notice));
        }
        var awaiting = accounts.Count == 0 || waiting.Count > 0;
        var summary = ranked.Count > 0 ? BoardSummary.Listed
            : notices.Count > 0 ? BoardSummary.Unavailable
            : awaiting ? BoardSummary.WaitingForUsage
            : lines.Any(l => l.Row.HasData && l.Row.IsBounded) ? BoardSummary.AllClear
            : BoardSummary.NoReportedLimits;
        var runningOut = ranked.Where(i => i.Reason.Section == PrioritySection.RunningOut).ToList();
        return new PriorityBoard(
            readings.Where(r => r.Pin != null && r.Pin.Item?.Reason.Section != PrioritySection.UsedUp).Select(r => r.Pin!).ToList(),
            runningOut,
            runningOut.Where(i => !i.IsPinned).ToList(),
            ranked.Where(i => i.Reason.Section == PrioritySection.UsedUp).ToList(),
            ranked.Where(i => i.Reason.Section == PrioritySection.UseItOrLoseIt && !i.IsPinned).ToList(),
            notices, waiting, summary,
            !awaiting && notices.Count == 0 && runningOut.Count == 0);
    }

    /// What the tray shows, in order: running out only, or (always-show) everything Priority lists.
    public IReadOnlyList<MetricRow> TrayRows(bool alwaysShow)
    {
        if (!alwaysShow) return RunningOut.Select(i => i.Row).ToList();
        var seen = new HashSet<string>();
        var rows = new List<MetricRow>();
        void Add(MetricRow r) { if (seen.Add(r.Id)) rows.Add(r); }
        foreach (var p in Pinned) Add(p.Row);
        foreach (var i in Attention) Add(i.Row);
        foreach (var i in UseItOrLoseIt) Add(i.Row);
        foreach (var i in UsedUp) Add(i.Row);
        return rows;
    }

    /// The count past maxItems; Used Up never counts.
    public int OverflowCount(bool alwaysShow, int maxItems)
    {
        var rows = TrayRows(alwaysShow);
        var usedUp = UsedUp.Select(i => i.Id).ToHashSet();
        return rows.Skip(maxItems).Count(r => !usedUp.Contains(r.Id));
    }
}

/// A limit on pace to run out before it resets stays so until its pace eases to 90% (port of BurningFast.swift).
public sealed class BurningFast
{
    public Dictionary<string, DateTimeOffset> Latched { get; } = new();

    public bool Contains(MetricRow row, DateTimeOffset now) => IsBurning(row, now, WasBurning(row, now));

    public bool WasBurning(MetricRow row, DateTimeOffset now) =>
        Latched.TryGetValue(row.Id, out var reset) && !NotificationLogic.ResetWindowAdvanced(row.ResetsAt, reset, now);

    public static bool IsBurning(MetricRow row, DateTimeOffset now, bool wasBurning) => row.MeterState(now) switch
    {
        MeterState.RunningOut => true,
        MeterState.CloseToLimit => wasBurning,
        _ => false,
    };

    /// Records which rows are burning at this reading.
    public void Update(IEnumerable<MetricRow> rows, DateTimeOffset now)
    {
        var next = new Dictionary<string, DateTimeOffset>();
        foreach (var r in rows)
            if (Contains(r, now)) next[r.Id] = r.ResetsAt ?? now;
        Latched.Clear();
        foreach (var kv in next) Latched[kv.Key] = kv.Value;
    }
}
