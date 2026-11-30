using System.Globalization;
using TrayQuota.Core.Models;

namespace TrayQuota.Core.Dashboard;

public enum DisplayMode { Used, Remaining }
public enum ResetDisplay { Relative, Absolute }
public enum Severity { Normal, Warning, Critical }
public enum MeterState { NoData, Spent, RunningOut, CloseToLimit, Healthy, Unpaced }
public enum PaceStatus { Ahead, OnTrack, Behind }

/// Warning/Critical % left. Critical always sits under Warning (port of PriorityLimits.swift).
public sealed record PriorityLimits
{
    public const int Step = 5;
    public static readonly PriorityLimits Standard = new(30, 10);
    public int Warning { get; }
    public int Critical { get; }

    public PriorityLimits(int warning, int critical)
    {
        Warning = Snap(warning, 20, 70);
        Critical = Math.Min(Snap(critical, 5, 25), Warning - Step);
    }

    /// Moving one onto the other pushes the other along.
    public PriorityLimits WithWarning(int w) { var nw = Snap(w, 20, 70); return new(nw, Critical >= nw ? nw - Step : Critical); }
    public PriorityLimits WithCritical(int c) { var nc = Snap(c, 5, 25); return new(Warning <= nc ? nc + Step : Warning, nc); }

    private static int Snap(int v, int lo, int hi) => Math.Clamp((int)Math.Round(v / (double)Step) * Step, lo, hi);
}

public static class Pace
{
    public sealed record Result(PaceStatus Status, double ProjectedUsage);

    public static Result? Evaluate(double used, double limit, DateTimeOffset resetsAt, TimeSpan period, DateTimeOffset now)
    {
        if (limit <= 0 || used <= 0 || ElapsedShare(resetsAt, period, now) is not { } share) return null;
        var projected = used / share;
        if (used >= limit) return new(PaceStatus.Behind, projected);
        var status = projected <= limit * 0.9 ? PaceStatus.Ahead : projected <= limit ? PaceStatus.OnTrack : PaceStatus.Behind;
        return new(status, projected);
    }

    /// How much of the window has passed, or null until a minute and 1% of it have, and once it resets.
    public static double? ElapsedShare(DateTimeOffset resetsAt, TimeSpan period, DateTimeOffset now)
    {
        if (period <= TimeSpan.Zero) return null;
        var elapsed = (now - (resetsAt - period)).TotalSeconds;
        if (elapsed < Math.Max(60, period.TotalSeconds * 0.01) || now >= resetsAt) return null;
        return elapsed / period.TotalSeconds;
    }
}

/// One metric row as the dashboard reads it (port of WidgetData).
public sealed record MetricRow
{
    public required string Id { get; init; }          // "{cardId}.{key}"
    public required string CardId { get; init; }
    public required MetricDescriptor Descriptor { get; init; }
    public required string Title { get; init; }
    public MetricKind Kind { get; init; } = MetricKind.Percent;
    public string? CurrencyCode { get; init; }
    public double Used { get; init; }
    public double? Limit { get; init; }
    public DateTimeOffset? ResetsAt { get; init; }
    public long? PeriodDurationMs { get; init; }
    public List<DateTimeOffset> Expiries { get; init; } = [];
    public List<MetricValue> Values { get; init; } = [];
    public string? BadgeText { get; init; }
    public bool HasData { get; init; } = true;
    public DisplayMode DisplayMode { get; init; } = DisplayMode.Used;
    public ResetDisplay ResetDisplay { get; init; } = ResetDisplay.Relative;
    public PriorityLimits Limits { get; init; } = PriorityLimits.Standard;
    public string? CountSuffix { get; init; }

    public bool IsBounded => Limit != null;
    public TimeSpan? Period => PeriodDurationMs is > 0 ? TimeSpan.FromMilliseconds(PeriodDurationMs.Value) : null;

    public double DisplayedValue => DisplayMode == DisplayMode.Remaining && Limit is { } l ? Math.Max(0, l - Used) : Used;

    public double Fraction => Limit is > 0 ? Math.Clamp(Round(DisplayedValue) / Limit.Value, 0, 1) : 0;
    public double RemainingFraction => Limit is > 0 ? Math.Clamp((Limit.Value - Used) / Limit.Value, 0, 1) : 0;

    public Severity Severity
    {
        get
        {
            if (!HasData || Limit is not > 0) return Severity.Normal;
            var left = (int)Math.Round(RemainingFraction * 100, MidpointRounding.AwayFromZero);
            if (left <= Limits.Critical) return Severity.Critical;
            return left <= Limits.Warning ? Severity.Warning : Severity.Normal;
        }
    }

    public bool IsSpent => HasData && Limit is > 0 && Round(Limit.Value - Used) <= 0;

    public double Round(double v) => Kind switch
    {
        MetricKind.Percent => Math.Round(v, MidpointRounding.AwayFromZero),
        MetricKind.Count => Math.Round(v * 10, MidpointRounding.AwayFromZero) / 10,
        _ => Math.Round(v * 100, MidpointRounding.AwayFromZero) / 100,
    };

    public MeterState MeterState(DateTimeOffset now)
    {
        if (!HasData) return Dashboard.MeterState.NoData;
        if (Limit is not > 0) return Dashboard.MeterState.Unpaced;
        if (IsSpent) return Dashboard.MeterState.Spent;
        if (PaceOf(now) is not { } pace) return Dashboard.MeterState.Unpaced;
        return pace.Status switch
        {
            PaceStatus.Ahead => Dashboard.MeterState.Healthy,
            PaceStatus.OnTrack => (int)Math.Round((1 - pace.ProjectedFraction) * 100) >= 1 ? Dashboard.MeterState.CloseToLimit : Dashboard.MeterState.RunningOut,
            _ => Dashboard.MeterState.RunningOut,
        };
    }

    public (PaceStatus Status, double ProjectedFraction)? PaceOf(DateTimeOffset now)
    {
        if (!HasData || Limit is not > 0 || ResetsAt is not { } reset || Period is not { } period) return null;
        if (Pace.Evaluate(Used, Limit.Value, reset, period, now) is not { } r) return null;
        if (r.Status != PaceStatus.Ahead && Used / Limit.Value < 0.05) return null;
        return (r.Status, r.ProjectedUsage / Limit.Value);
    }

    public string? PaceTooltip(DateTimeOffset now)
    {
        if (MeterState(now) == Dashboard.MeterState.Spent) return Formatters.L("Limit reached", "已達上限");
        if (PaceOf(now) is not { } p) return null;
        int Pct(double s) => (int)Math.Round(s * 100);
        return p.Status switch
        {
            PaceStatus.Ahead => Formatters.L($"~{Pct(1 - p.ProjectedFraction)}% left at reset", $"重置時約剩 {Pct(1 - p.ProjectedFraction)}%"),
            PaceStatus.OnTrack => Formatters.L($"~{Pct(p.ProjectedFraction)}% used at reset", $"重置時約用掉 {Pct(p.ProjectedFraction)}%"),
            _ => Formatters.L($"~{Math.Max(1, Pct(p.ProjectedFraction - 1))}% over limit at reset", $"重置前約超出上限 {Math.Max(1, Pct(p.ProjectedFraction - 1))}%"),
        };
    }

    /// Where the bar would be by now at an even pace, measured the way it fills.
    public double? PaceMark(DateTimeOffset now)
    {
        if (!HasData || Limit is not > 0 || ResetsAt is not { } reset || Period is not { } period) return null;
        if (Round(Limit.Value - Used) <= 0) return null;
        if (Pace.ElapsedShare(reset, period, now) is not { } share) return null;
        return DisplayMode == DisplayMode.Remaining ? 1 - share : share;
    }

    /// Time until the limit at the current pace.
    public TimeSpan? Runway(DateTimeOffset now)
    {
        if (PaceOf(now) is not { } p || Period is not { } period || Limit is not > 0) return null;
        return TimeSpan.FromSeconds(Math.Max(0, 1 - Used / Limit.Value) * period.TotalSeconds / p.ProjectedFraction);
    }

    // ---- text ----

    public string ValueText
    {
        get
        {
            if (!HasData) return "—";
            if (BadgeText != null) return Formatters.Text(BadgeText);
            if (Values.Count > 0) return Formatters.Number(Values[0].Number, Values[0].Kind, row: true, Values[0].CurrencyCode);
            return Formatters.Number(DisplayedValue, Kind, row: true, CurrencyCode) + (CountSuffix is { Length: > 0 } s ? " " + s.Trim() : "");
        }
    }

    /// "42% used" / "58% left" for bounded rows; the figures for unbounded ones.
    public string AmountText
    {
        get
        {
            if (!HasData) return Formatters.L("No data", "沒有資料");
            if (BadgeText != null) return Formatters.Text(BadgeText);
            if (Descriptor.IsResetCount)
            {
                var n = (int)Math.Floor(Values.FirstOrDefault()?.Number ?? 0);
                return Formatters.L(n == 1 ? "1 available" : $"{n} available", $"可用 {n} 次");
            }
            if (!IsBounded)
            {
                if (Values.Count == 0) return ValueText;
                var hasDollars = Values.Any(v => v.Kind == MetricKind.Dollars);
                return string.Join(" · ", Values.Where(v => !hasDollars || v.Label != "credits")
                    .Select(v => Formatters.Number(v.Number, v.Kind, row: true, v.CurrencyCode) + (string.IsNullOrEmpty(v.Label) ? "" : " " + Formatters.Text(v.Label))));
            }
            if (Kind == MetricKind.Percent) return Formatters.L($"{ValueText} {(DisplayMode == DisplayMode.Remaining ? "left" : "used")}", $"{(DisplayMode == DisplayMode.Remaining ? "剩餘" : "已用")} {ValueText}");
            var limitText = Formatters.Number(Limit!.Value, Kind, row: true, CurrencyCode);
            return DisplayMode == DisplayMode.Remaining ? Formatters.L($"{ValueText} left", $"剩餘 {ValueText}") : $"{ValueText} / {limitText}";
        }
    }

    /// The short value for the tray tooltip.
    public string TrayValue
    {
        get
        {
            if (!HasData) return "—";
            if (BadgeText != null) return Formatters.Text(BadgeText);
            if (Values.Count > 0) return Formatters.Number(Values[0].Number, Values[0].Kind, row: false, Values[0].CurrencyCode);
            if (Kind == MetricKind.Percent && Limit is > 0) return Formatters.Number(DisplayedValue / Limit.Value * 100, MetricKind.Percent, row: false);
            return Formatters.Number(DisplayedValue, Kind, row: false, CurrencyCode);
        }
    }

    /// Percent left 0–100 for bounded rows (drives the tray icon).
    public double? PercentLeft => IsBounded && Limit is > 0 ? RemainingFraction * 100 : null;

    public string? ResetText(DateTimeOffset now)
    {
        if (!HasData || ResetsAt is not { } r) return null;
        if (r <= now) return Formatters.L(Formatters.Imminent, "即將");
        return ResetDisplay == ResetDisplay.Relative ? Formatters.Duration(now, r) : Formatters.CompactClock(r, now);
    }

    public string? ResetTooltip(DateTimeOffset now)
    {
        if (!HasData || ResetsAt is not { } r || r <= now) return null;
        return ResetDisplay == ResetDisplay.Relative ? Formatters.CompactClock(r, now) : Formatters.Duration(now, r);
    }

    /// The color of a Limit Resets count: the reset that expires next.
    public Severity ExpirySeverity(DateTimeOffset now)
    {
        if (!HasData || Expiries.Count == 0) return Severity.Normal;
        var left = Expiries.Min() - now;
        return left <= TimeSpan.FromHours(48) ? Severity.Critical : left <= TimeSpan.FromDays(7) ? Severity.Warning : Severity.Normal;
    }

    /// A balance with no limit (credits left): its figure, else null.
    public MetricValue? Balance => !Descriptor.IsResetCount && HasData && Limit == null
        ? Descriptor.ResourcesOrEmpty.Where(r => r.Kind == ResourceKind.Balance).Select(r => r.ValueIn(Values)).FirstOrDefault(v => v != null)
        : null;

    /// Builds the row a descriptor reads from a snapshot. Null when the row has nothing to show.
    public static MetricRow? From(string cardId, MetricDescriptor d, ProviderSnapshot? snapshot, DisplayMode mode, ResetDisplay resetDisplay, PriorityLimits limits)
    {
        var line = snapshot?.Line(d.Label);
        var title = d.Title;
        var baseRow = new MetricRow
        {
            Id = $"{cardId}.{d.Key}", CardId = cardId, Descriptor = d, Title = title,
            DisplayMode = mode, ResetDisplay = resetDisplay, Limits = limits,
        };
        switch (line)
        {
            case ProgressLine p:
                return baseRow with
                {
                    Kind = p.Format.MetricKind,
                    CurrencyCode = p.Format.CurrencyCode,
                    CountSuffix = p.Format.Suffix,
                    Used = p.Used,
                    Limit = p.Limit,
                    ResetsAt = p.ResetsAt,
                    PeriodDurationMs = p.PeriodDurationMs,
                };
            case ValuesLine v:
                if (d.IsResetCount && (v.Values.FirstOrDefault()?.Number ?? 0) < 1) return null;
                return baseRow with
                {
                    Kind = v.Values.FirstOrDefault()?.Kind ?? MetricKind.Count,
                    Values = v.Values,
                    Expiries = v.Expiries ?? [],
                };
            case BadgeLine b:
                return baseRow with { BadgeText = b.Text, Kind = MetricKind.Count };
            default:
                if (snapshot != null && d.IsTimeRange)
                    return baseRow with { Kind = d.UnreportedKind, Values = [new MetricValue(0, d.UnreportedKind)] };
                return null;
        }
    }
}

public static class Formatters
{
    public const string Imminent = "soon";
    private static readonly CultureInfo En = CultureInfo.GetCultureInfo("en-US");
    public static bool? Use24Hour { get; set; } // null = system

    /// Show text in Traditional Chinese (Taiwan). The app turns it on; Core tests and the CLI stay English.
    public static bool Chinese { get; set; }
    private static readonly CultureInfo Tw = CultureInfo.GetCultureInfo("zh-TW");

    public static string L(string en, string zh) => Chinese ? zh : en;

    /// A display string that is also data (titles, labels, badges, messages), translated when Chinese is on.
    public static Func<string, string> Translate { get; set; } = s => s;
    public static string Text(string s) => Chinese ? Translate(s) : s;

    public static string Number(double value, MetricKind kind, bool row, string? currencyCode = null)
    {
        switch (kind)
        {
            case MetricKind.Percent:
                return $"{(int)Math.Round(Math.Clamp(value, 0, 100), MidpointRounding.AwayFromZero)}%";
            case MetricKind.Dollars:
                var symbol = CurrencySymbol(currencyCode ?? "USD");
                if (Math.Abs(value) >= 1000) return symbol + Compact(value);
                if (!row)
                {
                    var digits = value != 0 && Math.Abs(value) < 1 ? 2 : 0;
                    return symbol + value.ToString("N" + digits, En);
                }
                var whole = Math.Round(value * 100) % 100 == 0;
                return (value < 0 ? "-" : "") + symbol + Math.Abs(value).ToString(whole ? "N0" : "N2", En);
            default:
                if (Math.Abs(value) >= 1000) return Compact(value);
                return value.ToString("0.#", En);
        }
    }

    public static string CurrencySymbol(string code) => code.ToUpperInvariant() switch
    {
        "USD" => "$", "EUR" => "€", "GBP" => "£", "JPY" => "¥", "CNY" => "CN¥", "INR" => "₹", "CAD" => "CA$", "AUD" => "A$",
        "TWD" => "NT$", "KRW" => "₩", "BRL" => "R$", "CHF" => "CHF ",
        var c => c + " ",
    };

    private static string Compact(double v)
    {
        var a = Math.Abs(v);
        var (div, suf) = a >= 1e12 ? (1e12, "T") : a >= 1e9 ? (1e9, "B") : a >= 1e6 ? (1e6, "M") : (1e3, "K");
        return (v / div).ToString("0.#", En) + suf;
    }

    /// "4h 12m", "3mo 17d", "1y 2mo": largest unit and the next one down, rounded up to the minute.
    public static string? Duration(DateTimeOffset start, DateTimeOffset end)
    {
        var seconds = (end - start).TotalSeconds;
        if (!double.IsFinite(seconds) || seconds <= 0) return null;
        var endR = start.AddSeconds(Math.Ceiling(seconds / 60) * 60);
        var s = start.ToLocalTime().DateTime;
        var e = endR.ToLocalTime().DateTime;
        var months = (e.Year - s.Year) * 12 + e.Month - s.Month;
        if (s.AddMonths(months) > e) months--;
        if (months < 0) months = 0;
        var monthsEnd = s.AddMonths(months);
        var minutes = (long)Math.Round((e - monthsEnd).TotalMinutes);
        var parts = new (long N, string U)[]
        {
            (months / 12, L("y", " 年")), (months % 12, L("mo", " 個月")), (minutes / 1440, L("d", " 天")), (minutes % 1440 / 60, L("h", " 小時")), (minutes % 60, L("m", " 分")),
        };
        var first = Array.FindIndex(parts, p => p.N > 0);
        if (first < 0) return null;
        return string.Join(" ", parts.Skip(first).Take(2).Where(p => p.N > 0).Select(p => $"{p.N}{p.U}"));
    }

    public static string ShortTime(DateTimeOffset d)
    {
        var local = d.ToLocalTime();
        var h24 = Use24Hour ?? !CultureInfo.CurrentCulture.DateTimeFormat.ShortTimePattern.Contains('t');
        if (Chinese) return h24 ? local.ToString("HH:mm", En) : (local.Hour < 12 ? "上午 " : "下午 ") + local.ToString("h:mm", En);
        return h24 ? local.ToString("HH:mm", En) : local.ToString("h:mm tt", En);
    }

    public static string CompactClock(DateTimeOffset date, DateTimeOffset now)
    {
        var days = (date.ToLocalTime().Date - now.ToLocalTime().Date).Days;
        if (days <= 0) return ShortTime(date);
        if (days < 7) return (Chinese ? date.ToLocalTime().ToString("ddd", Tw) : date.ToLocalTime().ToString("ddd", En)) + " " + ShortTime(date);
        return Chinese ? date.ToLocalTime().ToString("M/d", En) : date.ToLocalTime().ToString("MMM d", En);
    }

    public static string DateAndTime(DateTimeOffset d) => Chinese
        ? d.ToLocalTime().ToString("M/d", En) + " " + ShortTime(d)
        : d.ToLocalTime().ToString("MMM d", En) + " at " + ShortTime(d);
}
