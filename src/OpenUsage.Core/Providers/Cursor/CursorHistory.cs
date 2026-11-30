using System.Text.Json.Nodes;
using OpenUsage.Core.Models;
using OpenUsage.Core.Net;
using static OpenUsage.Core.Providers.Cursor.PortJson;

namespace OpenUsage.Core.Providers.Cursor;

/// What the usage events of a span add up to. Only the figures the rows show are kept (the hover
/// breakdown is not ported).
public readonly record struct CursorTotals(double Spend, double Events, double Tokens)
{
    public CursorTotals Plus(CursorTotals o) => new(Spend + o.Spend, Events + o.Events, Tokens + o.Tokens);
}

public sealed record CursorUsageEvent(DateTimeOffset Date, CursorTotals Totals);

public sealed record CursorEventsPage(int TotalCount, List<CursorUsageEvent> Events);

/// Port of CursorUsageEvents: the dashboard's usage-events page.
public static class CursorUsageEvents
{
    /// On-demand usage, the only kind Cursor bills. Included, errored and free events carry a chargedCents
    /// too, but for them it is the value taken from the plan, not a charge.
    public const string ChargeableKind = "USAGE_EVENT_KIND_USAGE_BASED";
    private static readonly string[] TokenKinds = ["inputTokens", "cacheReadTokens", "cacheWriteTokens", "outputTokens"];

    /// Null when the page or any event on it is not what Cursor sends, so a day is never summed from part
    /// of its events. Cursor leaves out an empty event list, a zero chargedCents and a zero token kind.
    public static CursorEventsPage? ParsePage(HttpResult r)
    {
        if (r.Json() is not JsonObject obj || Number(obj["totalUsageEventsCount"]) is not { } total ||
            total < 0 || Math.Round(total) != total || total >= 1e15) return null;
        JsonArray events;
        if (obj["usageEventsDisplay"] == null) events = [];
        else if (obj["usageEventsDisplay"] is JsonArray a) events = a;
        else return null;

        var list = new List<CursorUsageEvent>();
        foreach (var raw in events)
        {
            if (raw is not JsonObject e || Number(e["timestamp"]) is not { } ms || ms < 0 || FromEpochMs(ms) is not { } date) return null;
            double spend = 0;
            if (Str(e["kind"]) == ChargeableKind && Bool(e["isChargeable"]) != false && e["chargedCents"] is { } rawCents)
            {
                if (Number(rawCents) is not { } cents || cents < 0) return null;
                spend = cents / 100;
            }
            JsonObject usage;
            if (e["tokenUsage"] == null) usage = new JsonObject();
            else if (e["tokenUsage"] is JsonObject u) usage = u;
            else return null;
            double tokens = 0;
            foreach (var kind in TokenKinds)
            {
                if (usage[kind] is not { } rawCount) continue;
                if (Number(rawCount) is not { } count || count < 0) return null;
                tokens += count;
            }
            list.Add(new CursorUsageEvent(date, new CursorTotals(spend, 1, tokens)));
        }
        return new CursorEventsPage((int)total, list);
    }

    /// One day's events summed: a day with no events reports zeros.
    public static CursorTotals Day(IEnumerable<CursorUsageEvent> events) =>
        events.Aggregate(new CursorTotals(0, 0, 0), (sum, e) => sum.Plus(e.Totals));
}

/// An account's read days, in memory only (port of UsageLedger). Today and yesterday are read on every
/// refresh; an older day until one read of it after its end succeeds.
public sealed class CursorUsageLedger
{
    public Dictionary<DateOnly, CursorTotals> Days { get; private set; } = new();
    private DateTimeOffset? _resumeAt;
    private DateOnly? _partialDay;

    /// `span` runs back from today.
    public List<DateOnly> Due(IReadOnlyList<DateOnly> span) =>
        span.Take(2).Concat(span.Skip(2).Where(d => !Days.ContainsKey(d) || d == _partialDay)).ToList();

    /// Days outside the span are dropped, and a due day that did not come back is unread, so a failed
    /// re-read removes the day instead of showing an old value.
    public void Record(IReadOnlyDictionary<DateOnly, CursorTotals> read, IEnumerable<DateOnly> due, IReadOnlyList<DateOnly> span)
    {
        var kept = span.ToHashSet();
        kept.ExceptWith(due);
        var next = Days.Where(kv => kept.Contains(kv.Key)).ToDictionary(kv => kv.Key, kv => kv.Value);
        foreach (var (k, v) in read) next[k] = v;
        Days = next;
        _partialDay = span.Count > 0 ? span[0] : null;
    }

    public bool IsHeld(DateTimeOffset now) => _resumeAt is { } t && now < t;
    public void Hold(TimeSpan wait, DateTimeOffset from) => _resumeAt = from + wait;
}

/// Reads Cursor's usage events a local day at a time: at most 4 days at once, for at most 20 seconds
/// (port of CursorHistorySource).
public sealed class CursorHistorySource(CursorUsageClient client, string accessToken, string accountId, TimeZoneInfo? zone = null)
{
    public TimeSpan Budget { get; init; } = TimeSpan.FromSeconds(20);
    public int MaxConcurrentDays { get; init; } = 4;
    public int PageSize { get; init; } = 1000;
    private readonly TimeZoneInfo _zone = zone ?? TimeZoneInfo.Local;

    private abstract record DayResult;
    private sealed record Read(CursorTotals Totals) : DayResult;
    private sealed record Failed(string Reason) : DayResult;
    private sealed record RateLimited(TimeSpan? RetryAfter) : DayResult;

    /// The local dates `count` days back from the day holding `now`, today first.
    public static List<DateOnly> DayStarts(int count, DateTimeOffset now, TimeZoneInfo zone)
    {
        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(now, zone).DateTime);
        return Enumerable.Range(0, count).Select(i => today.AddDays(-i)).ToList();
    }

    public async Task<(Dictionary<DateOnly, CursorTotals> Days, TimeSpan? RateLimitedFor)> ReadAsync(
        IReadOnlyList<DateOnly> days, DateTimeOffset asOf, CancellationToken ct)
    {
        var read = new Dictionary<DateOnly, CursorTotals>();
        var failures = new List<string>();
        TimeSpan? rateLimitedFor = null;
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(Budget);
        using var gate = new SemaphoreSlim(MaxConcurrentDays);
        var sync = new object();

        async Task One(DateOnly day)
        {
            try { await gate.WaitAsync(cts.Token).ConfigureAwait(false); }
            catch (OperationCanceledException) { return; }
            try
            {
                var result = await ReadDayAsync(day, asOf, cts.Token).ConfigureAwait(false);
                lock (sync)
                {
                    switch (result)
                    {
                        case Read r: read[day] = r.Totals; break;
                        case Failed f: failures.Add(f.Reason); break;
                        case RateLimited rl:
                            rateLimitedFor ??= rl.RetryAfter ?? TimeSpan.FromHours(1);
                            cts.Cancel();
                            break;
                    }
                }
            }
            catch (OperationCanceledException) { }
            finally { gate.Release(); }
        }

        await Task.WhenAll(days.Select(One)).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        if (failures.Count > 0)
            AppLog.Warn($"{accountId} usage history: {failures.Count} of {days.Count} days failed ({failures[0]})");
        if (cts.IsCancellationRequested && rateLimitedFor == null)
            AppLog.Warn($"{accountId} usage history: ran out of time with {days.Count - read.Count} of {days.Count} days missing");
        if (rateLimitedFor is { } wait) AppLog.Warn($"{accountId} usage history: rate limited; next read in {(int)wait.TotalSeconds}s");
        return (read, rateLimitedFor);
    }

    private DateTimeOffset StartOf(DateOnly day)
    {
        var local = day.ToDateTime(TimeOnly.MinValue, DateTimeKind.Unspecified);
        // A zone whose midnight doesn't exist that day (a DST jump at 00:00) starts at the first valid hour.
        while (_zone.IsInvalidTime(local)) local = local.AddHours(1);
        var offset = _zone.GetUtcOffset(local);
        return new DateTimeOffset(local, offset);
    }

    private async Task<DayResult> ReadDayAsync(DateOnly day, DateTimeOffset asOf, CancellationToken ct)
    {
        var start = StartOf(day);
        var next = StartOf(day.AddDays(1));
        var endMs = Math.Min(next.ToUnixTimeMilliseconds(), asOf.ToUnixTimeMilliseconds()) - 1;
        var events = new List<CursorUsageEvent>();
        int? expectedTotal = null;
        for (var page = 1; ; page++)
        {
            HttpResult response;
            try
            {
                response = await client.FetchUsageEventsPageAsync(accessToken, start.ToUnixTimeMilliseconds(), endMs, page, PageSize, ct)
                    .ConfigureAwait(false) ?? throw new InvalidOperationException();
            }
            catch (OperationCanceledException) { throw; }
            catch (InvalidOperationException) { return new Failed("request could not be prepared from the current session"); }
            catch (Exception) { return new Failed("request failed"); }
            if (response.Status == 429) return new RateLimited(CappedRetryAfter(response, asOf));
            if (!response.IsSuccess) return new Failed($"HTTP {response.Status}");
            var parsed = CursorUsageEvents.ParsePage(response);
            if (parsed == null || parsed.Events.Any(e => DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(e.Date, _zone).DateTime) != day))
                return new Failed("invalid response");
            if (expectedTotal != null && expectedTotal != parsed.TotalCount) return new Failed("incomplete pages");
            expectedTotal = parsed.TotalCount;
            events.AddRange(parsed.Events);
            if (events.Count == parsed.TotalCount) return new Read(CursorUsageEvents.Day(events));
            if (events.Count > parsed.TotalCount || parsed.Events.Count == 0) return new Failed("incomplete pages");
        }
    }

    /// Retry-After, positive and no longer than an hour; null reads as an hour.
    private static TimeSpan? CappedRetryAfter(HttpResult r, DateTimeOffset now)
    {
        var wait = ProviderException.RetryAfterOf(r, now);
        if (wait is not { } w || w <= TimeSpan.Zero) return null;
        return w > TimeSpan.FromHours(1) ? TimeSpan.FromHours(1) : w;
    }
}
