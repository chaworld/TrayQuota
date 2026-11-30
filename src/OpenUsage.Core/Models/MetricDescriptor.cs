namespace OpenUsage.Core.Models;

public enum ResourceKind { Consumption, Balance }

public enum ResourceSource { Progress, Value, ProgressOrValue }

/// One CLI resource exported from a metric line (port of upstream LimitResourceDescriptor).
public sealed record ResourceSpec(
    string Key,
    ResourceKind Kind,
    string Unit,
    ResourceSource Source = ResourceSource.Progress,
    MetricKind? ValueKind = null,
    string? ValueLabel = null)
{
    public MetricValue? ValueIn(IEnumerable<MetricValue> values) =>
        Source == ResourceSource.Progress
            ? null
            : values.FirstOrDefault(v => v.Kind == ValueKind && (ValueLabel == null || v.Label == ValueLabel));
}

/// A metric an account can show (port of upstream WidgetDescriptor). Declaration order is the default row order.
/// Key: stable key for layout/pin/hide (e.g. "session"). Label: the MetricLine.Label this row reads.
/// Title: row title. IsTimeRange: Today/Yesterday/Last 30 Days style rows, shown at 0 when unreported
/// (UnreportedKind says which zero to show). IsResetCount: the Limit Resets row (values line with expiries).
public sealed record MetricDescriptor(
    string Key,
    string Label,
    string Title,
    IReadOnlyList<ResourceSpec>? Resources = null,
    bool IsTimeRange = false,
    MetricKind UnreportedKind = MetricKind.Dollars,
    bool IsResetCount = false)
{
    public IReadOnlyList<ResourceSpec> ResourcesOrEmpty => Resources ?? [];

    /// A limit row exported as one CLI resource with the same key.
    public static MetricDescriptor Limit(string key, string label, string unit = "percent", ResourceKind kind = ResourceKind.Consumption) =>
        new(key, label, label, [new ResourceSpec(key, kind, unit)]);
}
