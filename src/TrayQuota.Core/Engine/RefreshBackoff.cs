using TrayQuota.Core.Net;

namespace TrayQuota.Core.Engine;

public static class RefreshSetting
{
    public static readonly TimeSpan Interval = TimeSpan.FromMinutes(5);
    public static readonly TimeSpan FailureBackoffBase = Interval;
    public static readonly TimeSpan FailureBackoffCap = TimeSpan.FromHours(1);
    public static readonly TimeSpan[] OfflineRetryDelays = new[] { 2, 4, 8, 16, 32 }.Select(s => TimeSpan.FromSeconds(s)).ToArray();
    public static readonly TimeSpan ProviderTimeout = TimeSpan.FromSeconds(120);
}

public enum FailureKind { RateLimited, Unreachable, Offline, Refused }

public sealed record RefreshFailure(string Message, FailureKind Kind, TimeSpan? RetryAfter = null)
{
    public static RefreshFailure From(Exception e) => e switch
    {
        ProviderException { Kind: ProviderErrorKind.RateLimited } p =>
            new(p.Message, FailureKind.RateLimited, p.RetryAfter is { } r ? TimeSpan.FromTicks(Math.Min(r.Ticks, RefreshSetting.FailureBackoffCap.Ticks)) : null),
        ProviderException { Kind: ProviderErrorKind.Offline } p => new(p.Message, FailureKind.Offline),
        ProviderException { Kind: ProviderErrorKind.Unreachable } p => new(p.Message, FailureKind.Unreachable),
        HttpRequestException h => new(h.Message, FailureKind.Unreachable),
        _ => new(e.Message, FailureKind.Refused),
    };
}

/// Port of RefreshBackoff.swift.
public sealed record RefreshBackoff(int Failures, DateTimeOffset RetryAt, bool ProviderAsked, string Message)
{
    public bool Holds(DateTimeOffset now, bool forced) => now < RetryAt && (ProviderAsked || !forced);

    public static RefreshBackoff After(RefreshFailure failure, RefreshBackoff? previous, DateTimeOffset now)
    {
        var failures = previous?.Failures ?? 0;
        return failure.Kind switch
        {
            FailureKind.Unreachable or FailureKind.Offline => new(failures, now + RefreshSetting.FailureBackoffBase, false, failure.Message),
            FailureKind.Refused => new(failures + 1, now + Delay(failures + 1), false, failure.Message),
            _ => new(failures + 1, now + (failure.RetryAfter is { } asked && asked > TimeSpan.Zero ? asked : Delay(failures + 1)), true, failure.Message),
        };
    }

    public static TimeSpan Delay(int failures)
    {
        var doublings = Math.Min(Math.Max(failures - 1, 0), 16);
        var seconds = RefreshSetting.FailureBackoffBase.TotalSeconds * Math.Pow(2, doublings);
        return TimeSpan.FromSeconds(Math.Min(seconds, RefreshSetting.FailureBackoffCap.TotalSeconds));
    }
}
