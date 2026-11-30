using System.Text.Json.Serialization;

namespace OpenUsage.Core.Models;

public enum MetricKind { Percent, Dollars, Count }

public enum FormatKind { Percent, Dollars, Currency, Count }

/// How a progress line's used/limit are written: percent, dollars, a currency, or a count with a suffix.
public sealed record ProgressFormat(FormatKind Kind, string? CurrencyCode = null, string? Suffix = null)
{
    public static readonly ProgressFormat Percent = new(FormatKind.Percent);
    public static readonly ProgressFormat Dollars = new(FormatKind.Dollars);
    public static ProgressFormat Currency(string code) => new(FormatKind.Currency, code);
    public static ProgressFormat Count(string suffix) => new(FormatKind.Count, Suffix: suffix);

    [JsonIgnore]
    public MetricKind MetricKind => Kind switch
    {
        FormatKind.Percent => MetricKind.Percent,
        FormatKind.Count => MetricKind.Count,
        _ => MetricKind.Dollars,
    };
}

public sealed record MetricValue(double Number, MetricKind Kind, string? Label = null, string? CurrencyCode = null);

[JsonPolymorphic(TypeDiscriminatorPropertyName = "type")]
[JsonDerivedType(typeof(ProgressLine), "progress")]
[JsonDerivedType(typeof(ValuesLine), "values")]
[JsonDerivedType(typeof(BadgeLine), "badge")]
public abstract record MetricLine(string Label);

/// A bounded limit: used of limit, with an optional reset and window length.
public sealed record ProgressLine(
    string Label,
    double Used,
    double Limit,
    ProgressFormat Format,
    DateTimeOffset? ResetsAt = null,
    long? PeriodDurationMs = null) : MetricLine(Label);

/// One or more figures with no bar: balances, a day's spend, tokens, reset counts (with expiries).
public sealed record ValuesLine(string Label, List<MetricValue> Values, List<DateTimeOffset>? Expiries = null) : MetricLine(Label);

/// A status text.
public sealed record BadgeLine(string Label, string Text) : MetricLine(Label);

public sealed record ProviderSnapshot(
    string CardId,
    string DisplayName,
    string? Plan,
    List<MetricLine> Lines,
    string? Notice,
    DateTimeOffset RefreshedAt)
{
    /// Two refresh intervals.
    public static readonly TimeSpan StalenessThreshold = TimeSpan.FromMinutes(10);

    public MetricLine? Line(string label) => Lines.FirstOrDefault(l => l.Label == label);
    [JsonIgnore] public DateTimeOffset StaleAt => RefreshedAt + StalenessThreshold;
    public bool IsStale(DateTimeOffset now) => now >= StaleAt;
}
