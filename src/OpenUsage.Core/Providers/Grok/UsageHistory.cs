using OpenUsage.Core.Models;

namespace OpenUsage.Core.Providers.Grok;

/// One quantity a provider reports for a span (port of upstream UsageMeasure). Never estimated, never priced.
internal enum UsageMeasure
{
    Spend, ByokSpend, UsageValue, Credits, UsageEvents, Requests, Turns, Tokens,
    InputTokens, CacheReadTokens, CacheWriteTokens, OutputTokens, ReasoningTokens,
}

internal static class UsageMeasureInfo
{
    public static MetricValue ToMetricValue(this UsageMeasure m, double number) => m switch
    {
        UsageMeasure.Spend or UsageMeasure.UsageValue => new MetricValue(number, MetricKind.Dollars),
        UsageMeasure.ByokSpend => new MetricValue(number, MetricKind.Dollars, "BYOK"),
        UsageMeasure.Credits => new MetricValue(number, MetricKind.Count, "credits"),
        UsageMeasure.UsageEvents => new MetricValue(number, MetricKind.Count, "events"),
        UsageMeasure.Requests => new MetricValue(number, MetricKind.Count, "requests"),
        UsageMeasure.Turns => new MetricValue(number, MetricKind.Count, "turns"),
        _ => new MetricValue(number, MetricKind.Count, "tokens"),
    };
}

/// The measures a provider reported for one span. A missing measure was not reported, which is never zero.
internal sealed class UsageTotals
{
    public Dictionary<UsageMeasure, double> Values { get; } = new();

    public static UsageTotals Zero(params UsageMeasure[] measures)
    {
        var t = new UsageTotals();
        foreach (var m in measures) t.Values[m] = 0;
        return t;
    }

    public double? this[UsageMeasure m] => Values.TryGetValue(m, out var v) ? v : null;

    /// Sums what either reports, so a day missing a measure doesn't cost the range the rest of it.
    public UsageTotals Adding(UsageTotals other)
    {
        var sum = new UsageTotals();
        foreach (var (k, v) in Values) sum.Values[k] = v;
        foreach (var (k, v) in other.Values) sum.Values[k] = sum.Values.TryGetValue(k, out var x) ? x + v : v;
        return sum;
    }
}

/// A UTC day's figures. (Per-model detail is not kept: the usage-details popup is out of scope.)
internal sealed record UsageDay(UsageTotals Totals);

internal enum UsageWindowKind { Today, Yesterday, LastDays, PriorDays, ThisWeek, ThisMonth }

internal readonly record struct UsageWindow(UsageWindowKind Kind, int Count = 0)
{
    public static readonly UsageWindow Today = new(UsageWindowKind.Today);
    public static readonly UsageWindow Yesterday = new(UsageWindowKind.Yesterday);
    public static readonly UsageWindow ThisWeek = new(UsageWindowKind.ThisWeek);
    public static readonly UsageWindow ThisMonth = new(UsageWindowKind.ThisMonth);
    public static UsageWindow LastDays(int n) => new(UsageWindowKind.LastDays, n);
    public static UsageWindow PriorDays(int n) => new(UsageWindowKind.PriorDays, n);

    public string Title => Kind switch
    {
        UsageWindowKind.Today => "Today",
        UsageWindowKind.Yesterday => "Yesterday",
        UsageWindowKind.LastDays => $"Last {Count} Days",
        UsageWindowKind.PriorDays => $"Prior {Count} Days",
        UsageWindowKind.ThisWeek => "This Week",
        _ => "This Month",
    };

    public string Phrase => Kind switch
    {
        UsageWindowKind.Today => "today",
        UsageWindowKind.Yesterday => "yesterday",
        UsageWindowKind.LastDays => $"in {Count} days",
        UsageWindowKind.PriorDays => $"in prior {Count} days",
        UsageWindowKind.ThisWeek => "this week",
        _ => "this month",
    };

    /// Days back from today; null for a window whose length depends on the calendar.
    public (int Lower, int Upper)? DayOffsets => Kind switch
    {
        UsageWindowKind.Today => (0, 0),
        UsageWindowKind.Yesterday => (1, 1),
        UsageWindowKind.LastDays => (0, Count - 1),
        UsageWindowKind.PriorDays => (1, Count),
        _ => null,
    };
}

/// Usage a provider reported per UTC day, as of one moment (port of upstream UsageHistory over a UTC calendar;
/// weeks start on Monday, like OpenRouter's ISO 8601 calendar).
internal sealed class UsageHistory(DateTimeOffset asOf)
{
    public DateTimeOffset AsOf { get; } = asOf;
    public DateOnly Today => DateOnly.FromDateTime(AsOf.UtcDateTime);
    /// Keyed by UTC day; a day that is absent was not read.
    public Dictionary<DateOnly, UsageDay> Days { get; init; } = new();
    /// A window's totals as the provider reported them; each measure they report wins over the sum of days.
    public Dictionary<UsageWindow, UsageTotals> Reported { get; set; } = new();

    public static List<DateOnly> DayStarts(IEnumerable<int> offsets, DateTimeOffset now)
    {
        var today = DateOnly.FromDateTime(now.UtcDateTime);
        return offsets.Select(o => today.AddDays(-o)).ToList();
    }

    /// The sum of the window's days that have been read, under what the provider reported for the window;
    /// null when neither exists.
    public UsageTotals? Totals(UsageWindow window)
    {
        var days = DaysIn(window);
        UsageTotals? summed = days.Count == 0 ? null : days.Skip(1).Aggregate(days[0].Totals, (acc, d) => acc.Adding(d.Totals));
        if (!Reported.TryGetValue(window, out var reported)) return summed;
        var merged = new UsageTotals();
        if (summed != null) foreach (var (k, v) in summed.Values) merged.Values[k] = v;
        foreach (var (k, v) in reported.Values) merged.Values[k] = v;
        return merged;
    }

    private List<UsageDay> DaysIn(UsageWindow window)
    {
        if (window.DayOffsets is { } o)
            return DayStarts(Enumerable.Range(o.Lower, o.Upper - o.Lower + 1), AsOf)
                .Select(d => Days.TryGetValue(d, out var day) ? day : null).OfType<UsageDay>().ToList();
        var today = Today;
        DateOnly start = window.Kind == UsageWindowKind.ThisWeek
            ? today.AddDays(-(((int)today.DayOfWeek + 6) % 7))
            : new DateOnly(today.Year, today.Month, 1);
        DateOnly end = window.Kind == UsageWindowKind.ThisWeek ? start.AddDays(7) : start.AddMonths(1);
        return Days.Where(kv => kv.Key >= start && kv.Key < end).Select(kv => kv.Value).ToList();
    }
}

/// What one history row shows: "Today  $1.20 · 1.2M tokens", or one measure over a window.
internal sealed record HistoryRow(UsageWindow Window, UsageMeasure Measure, UsageMeasure? Then = null, string? MeasureTitle = null)
{
    public string Title => MeasureTitle ?? Window.Title;

    /// Rows for a window: the first measure, then optionally a second.
    public static HistoryRow For(UsageWindow window, UsageMeasure first, UsageMeasure? then = null) => new(window, first, then);

    /// "Requests  4.1K in 30 days".
    public static HistoryRow Over(string title, UsageMeasure measure, UsageWindow window) => new(window, measure, null, title);

    /// Null when none of the row's figures was reported.
    public ValuesLine? Line(UsageHistory history)
    {
        var totals = history.Totals(Window);
        if (totals == null) return null;
        List<MetricValue> values;
        if (MeasureTitle == null)
            values = new[] { Measure, Then }.OfType<UsageMeasure>()
                .Select(m => totals[m] is { } n ? m.ToMetricValue(n) : null).OfType<MetricValue>().ToList();
        else
            values = totals[Measure] is { } n
                ? [new MetricValue(n, Measure.ToMetricValue(n).Kind, Window.Phrase)]
                : [];
        return values.Count == 0 ? null : new ValuesLine(Title, values);
    }

    /// The descriptor for this row (a values row; window rows read 0 when unreported).
    public MetricDescriptor Descriptor(string key) =>
        new(key, Title, Title, null, IsTimeRange: MeasureTitle == null, UnreportedKind: Measure.ToMetricValue(0).Kind);
}
