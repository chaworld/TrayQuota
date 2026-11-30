namespace TrayQuota.Core.Providers.Grok;

/// An account's read UTC days, in memory only (port of upstream UsageLedger, without the rate-limit hold:
/// neither Ollama nor OpenRouter reports one). Its history source is its only writer.
internal sealed class UsageLedger
{
    public Dictionary<DateOnly, UsageDay> Days { get; private set; } = new();
    /// Today at the last record, whose read ended before the day did.
    private DateOnly? _partialDay;
    private (DateTimeOffset At, DateOnly Today)? _lastRead;

    /// `span` runs back from today. Today and yesterday are read on every refresh, an older day until one
    /// read of it after its end succeeds.
    public List<DateOnly> Due(IReadOnlyList<DateOnly> span) =>
        span.Take(2).Concat(span.Skip(2).Where(d => !Days.ContainsKey(d) || d == _partialDay)).ToList();

    /// Days outside `span` are dropped, and a due day that did not come back is unread, so a failed re-read
    /// removes the day instead of showing an old value.
    public void Record(IReadOnlyDictionary<DateOnly, UsageDay> read, IReadOnlyList<DateOnly> due, IReadOnlyList<DateOnly> span)
    {
        var kept = span.Except(due).ToHashSet();
        var next = Days.Where(kv => kept.Contains(kv.Key)).ToDictionary(kv => kv.Key, kv => kv.Value);
        foreach (var (d, day) in read) next[d] = day;
        Days = next;
        _partialDay = span.Count > 0 ? span[0] : null;
    }

    /// Whether nothing is due for a source that rereads once per `interval`: the last read was sent on this
    /// same day, less than `interval` ago. A new day is read at once.
    public bool IsResting(IReadOnlyList<DateOnly> span, DateTimeOffset now, TimeSpan interval) =>
        _lastRead is { } last && span.Count > 0 && last.Today == span[0] && now < last.At + interval;

    public void NoteRead(DateTimeOffset now, DateOnly today) => _lastRead = (now, today);

    /// A forced refresh reads today and yesterday again at once.
    public void ForgetLastRead() => _lastRead = null;

    /// Reads the due days and returns every read day (port of AccountProviderRuntime.refreshHistory). Never
    /// throws, so history cannot fail the card: a failed read leaves the due days unread.
    public async Task<UsageHistory> RefreshAsync(
        DateTimeOffset asOf, int dayCount, TimeSpan? rereadInterval, bool forced,
        Func<IReadOnlyList<DateOnly>, Task<Dictionary<DateOnly, UsageDay>>> read)
    {
        if (forced) ForgetLastRead();
        var span = UsageHistory.DayStarts(Enumerable.Range(0, dayCount), asOf);
        if (rereadInterval is { } interval && IsResting(span, asOf, interval))
            return new UsageHistory(asOf) { Days = new Dictionary<DateOnly, UsageDay>(Days) };
        var due = Due(span);
        NoteRead(asOf, span[0]);
        Dictionary<DateOnly, UsageDay> got;
        try { got = await read(due).ConfigureAwait(false); }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            AppLog.Warn($"usage history read failed: {e.Message}");
            got = new();
        }
        Record(got, due, span);
        return new UsageHistory(asOf) { Days = new Dictionary<DateOnly, UsageDay>(Days) };
    }
}
