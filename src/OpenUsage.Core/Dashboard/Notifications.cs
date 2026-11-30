namespace OpenUsage.Core.Dashboard;

public enum Milestone { Critical, Warning, BurningFast, UseItOrLoseIt }

public enum PaceBucket { Untracked = -1, Healthy = 0, Close = 1, RunningOut = 2 }

public sealed record NotificationState
{
    public DateTimeOffset? ResetsAt { get; init; }
    public HashSet<Milestone> Fired { get; init; } = new();
    public PaceBucket PreviousBucket { get; init; } = PaceBucket.Untracked;
    public Severity PreviousSeverity { get; init; } = Severity.Normal;
    public bool Primed { get; init; }

    public NotificationState Copy() => this with { Fired = new HashSet<Milestone>(Fired) };
}

/// Port of PaceNotificationLogic.swift.
public static class NotificationLogic
{
    public static readonly TimeSpan UseItOrLoseItLead = TimeSpan.FromHours(24);
    public const long DayMs = 24L * 60 * 60 * 1000;

    public static string Title(Milestone m) => m switch
    {
        Milestone.Critical => Formatters.L("Critical", "嚴重不足"),
        Milestone.Warning => Formatters.L("Warning", "額度偏低"),
        Milestone.BurningFast => Formatters.L("Burning Fast", "消耗過快"),
        _ => Formatters.L("Use It or Lose It", "快重置了,記得用"),
    };

    public static string Body(Milestone m, PriorityLimits l) => m switch
    {
        Milestone.Critical => Formatters.L($"{l.Critical}% or less left for this window.", $"這個週期只剩 {l.Critical}% 以下。"),
        Milestone.Warning => Formatters.L($"{l.Warning}% or less left for this window.", $"這個週期只剩 {l.Warning}% 以下。"),
        Milestone.BurningFast => Formatters.L("May run out before the limit resets.", "照目前速度,可能在重置前用完。"),
        _ => Formatters.L("Over 50% left, resets in under 24 hours.", "還剩超過 50%,24 小時內就會重置。"),
    };

    public static bool IsLevel(Milestone m) => m is Milestone.Critical or Milestone.Warning;

    public static PaceBucket Bucket(MeterState s) => s switch
    {
        MeterState.Healthy => PaceBucket.Healthy,
        MeterState.CloseToLimit => PaceBucket.Close,
        MeterState.RunningOut or MeterState.Spent => PaceBucket.RunningOut,
        _ => PaceBucket.Untracked,
    };

    public static (List<Milestone> Fire, NotificationState Next) Transitions(
        MeterState state, Severity severity, DateTimeOffset? resetsAt, bool unusedNearReset, NotificationState previous, DateTimeOffset now)
    {
        var next = CarriedOver(previous, resetsAt, now);
        var bucket = Bucket(state);
        if (state == MeterState.NoData) return ([], next);
        if (!next.Primed)
        {
            return ([], next with
            {
                Primed = true, PreviousBucket = bucket, PreviousSeverity = severity,
                Fired = unusedNearReset ? [Milestone.UseItOrLoseIt] : [],
            });
        }
        var fire = new List<Milestone>();
        var fired = next.Fired;
        void Candidate(Milestone m) { if (!fired.Contains(m)) fire.Add(m); }
        var prevBucket = next.PreviousBucket;
        if (bucket != PaceBucket.Untracked)
        {
            if (bucket >= PaceBucket.RunningOut && prevBucket < PaceBucket.RunningOut) Candidate(Milestone.BurningFast);
            if (bucket == PaceBucket.Healthy) fired.Remove(Milestone.BurningFast);
            prevBucket = bucket;
        }
        if (severity == Severity.Critical && next.PreviousSeverity != Severity.Critical) Candidate(Milestone.Critical);
        if (severity != Severity.Normal && next.PreviousSeverity == Severity.Normal) Candidate(Milestone.Warning);
        if (severity != Severity.Critical) fired.Remove(Milestone.Critical);
        if (severity == Severity.Normal) fired.Remove(Milestone.Warning);
        if (unusedNearReset) Candidate(Milestone.UseItOrLoseIt);
        return (fire, next with { PreviousBucket = prevBucket, PreviousSeverity = severity, Fired = fired });
    }

    public static NotificationState CarriedOver(NotificationState previous, DateTimeOffset? resetsAt, DateTimeOffset now)
    {
        var next = previous.Copy();
        if (ResetWindowAdvanced(resetsAt, previous.ResetsAt, now))
            next = next with { Fired = [], PreviousSeverity = Severity.Normal, PreviousBucket = PaceBucket.Untracked };
        return next with { ResetsAt = resetsAt ?? previous.ResetsAt };
    }

    /// Only windows longer than a day, never a dollar cap: resets within 24h with over 50% left.
    public static bool IsUnusedNearReset(MetricRow row, DateTimeOffset now)
    {
        if (!row.HasData || row.Kind == Models.MetricKind.Dollars || row.ResetsAt is not { } reset || row.PeriodDurationMs is not { } ms || ms <= DayMs) return false;
        var until = reset - now;
        return until > TimeSpan.Zero && until <= UseItOrLoseItLead && (int)Math.Round(row.RemainingFraction * 100) > 50;
    }

    /// A new window starts only once the old reset has passed.
    public static bool ResetWindowAdvanced(DateTimeOffset? resetsAt, DateTimeOffset? previousReset, DateTimeOffset now)
    {
        if (resetsAt is not { } r) return false;
        if (previousReset is not { } p) return true;
        return p <= now && (r - p).TotalSeconds > 1;
    }
}

/// Port of QuotaNotificationEvaluator.swift. `post` returns whether the notification was shown.
public sealed class NotificationEvaluator(Func<string, string, string, bool> post)
{
    private Dictionary<string, NotificationState> _state = new();

    /// rows: every visible bounded row; isOn: whether that milestone's Notify switch is on; name: "Claude · Work".
    public void Evaluate(IEnumerable<MetricRow> rows, Func<Milestone, bool> isOn, Func<string, string> accountName, DateTimeOffset now)
    {
        var next = new Dictionary<string, NotificationState>();
        foreach (var row in rows.Where(r => r.IsBounded))
        {
            var previous = _state.TryGetValue(row.Id, out var s) ? s : new NotificationState();
            var (fire, state) = NotificationLogic.Transitions(row.MeterState(now), row.Severity, row.ResetsAt,
                NotificationLogic.IsUnusedNearReset(row, now), previous, now);
            bool paceDelivered = false, levelDelivered = false;
            foreach (var m in fire)
            {
                if (levelDelivered && NotificationLogic.IsLevel(m)) { state.Fired.Add(m); continue; }
                var delivered = isOn(m) && post(NotificationLogic.Title(m), $"{accountName(row.CardId)} {Formatters.Text(row.Title)}", NotificationLogic.Body(m, row.Limits));
                if (!delivered) continue;
                if (m == Milestone.BurningFast) paceDelivered = true;
                if (NotificationLogic.IsLevel(m)) levelDelivered = true;
                state.Fired.Add(m);
            }
            var held = NotificationLogic.CarriedOver(previous, row.ResetsAt, now);
            if (fire.Contains(Milestone.BurningFast) && !paceDelivered) state = state with { PreviousBucket = held.PreviousBucket };
            if (fire.Any(NotificationLogic.IsLevel) && !levelDelivered) state = state with { PreviousSeverity = held.PreviousSeverity };
            next[row.Id] = state;
        }
        _state = next;
    }
}
