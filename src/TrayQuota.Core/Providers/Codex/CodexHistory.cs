using System.Globalization;
using System.Text.Json.Nodes;
using TrayQuota.Core.Models;
using TrayQuota.Core.Net;
using TrayQuota.Core.Providers.Claude;

namespace TrayQuota.Core.Providers.Codex;

/// The text tokens ChatGPT counted per UTC day, read from `analytics/daily-workspace-usage-counts`
/// (port of CodexHistorySource + CodexUsageReports.counts + UsageLedger; totals only, no model breakdown).
/// A day maps to its token count; null means the day was read but reported no tokens.
internal sealed class CodexLedger
{
    public const int SpanDays = 30;
    private static readonly TimeSpan RereadInterval = TimeSpan.FromHours(1);

    private readonly Dictionary<string, double?> _days = new();
    private DateTimeOffset? _resumeAt;
    private string? _partialDay;
    private (DateTimeOffset At, string Today)? _lastRead;

    public IReadOnlyDictionary<string, double?> Days => _days;

    public static string DateOf(DateTimeOffset day) => day.UtcDateTime.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    /// `SpanDays` UTC dates, today first.
    public static List<string> Span(DateTimeOffset now) =>
        Enumerable.Range(0, SpanDays).Select(i => DateOf(now.AddDays(-i))).ToList();

    /// Reads what is due (today and yesterday every hour and at the start of a UTC day, older days until one
    /// read of them succeeds) and returns every read day. Never throws, so history can't fail the card.
    public async Task RefreshAsync(CodexUsageClient client, string accessToken, string? accountId, DateTimeOffset now, bool forced, CancellationToken ct)
    {
        var span = Span(now);
        if (forced) _lastRead = null;
        if (_lastRead is { } last && last.Today == span[0] && now < last.At + RereadInterval) return;
        var due = span.Take(2).Concat(span.Skip(2).Where(d => !_days.ContainsKey(d) || d == _partialDay)).ToList();
        if (_resumeAt is { } resume && now < resume)
        {
            Record(new Dictionary<string, double?>(), due, span);
            return;
        }
        _lastRead = (now, span[0]);
        var (read, wait) = await ReadAsync(client, due, accessToken, accountId, now, ct).ConfigureAwait(false);
        Record(read, due, span);
        if (wait is { } w) _resumeAt = now + w;
    }

    /// Days outside the span are dropped, and a due day that didn't come back is unread.
    private void Record(Dictionary<string, double?> read, List<string> due, List<string> span)
    {
        var kept = span.Except(due).ToHashSet();
        foreach (var key in _days.Keys.Where(k => !kept.Contains(k)).ToList()) _days.Remove(key);
        foreach (var (k, v) in read) _days[k] = v;
        _partialDay = span[0];
    }

    private static async Task<(Dictionary<string, double?> Days, TimeSpan? Wait)> ReadAsync(
        CodexUsageClient client, List<string> due, string accessToken, string? accountId, DateTimeOffset now, CancellationToken ct)
    {
        var none = new Dictionary<string, double?>();
        const string path = "analytics/daily-workspace-usage-counts";
        var ordered = due.Order(StringComparer.Ordinal).ToList();
        var query = new List<KeyValuePair<string, string>>
        {
            new("start_date", ordered[0]), new("end_date", ordered[^1]), new("group_by", "day"), new("workspace_user", "true"),
        };
        HttpResult response;
        try { response = await client.FetchReportAsync(path, query, accessToken, accountId, ct).ConfigureAwait(false); }
        catch (ProviderException)
        {
            AppLog.Warn("codex usage history: request failed");
            return (none, null);
        }
        if (response.Status == 429)
        {
            var wait = ProviderException.RetryAfterOf(response, now) ?? TimeSpan.FromHours(1);
            AppLog.Warn($"codex usage history: rate limited; next read in {(int)wait.TotalSeconds}s");
            return (none, wait);
        }
        if (!response.IsSuccess)
        {
            AppLog.Warn($"codex usage history: HTTP {response.Status}");
            return (none, null);
        }
        if (ParseCounts(response.Body) is not { } parsed)
        {
            AppLog.Warn("codex usage history: invalid response");
            return (none, null);
        }
        return (due.ToDictionary(d => d, d => parsed.TryGetValue(d, out var tokens) ? tokens : null), null);
    }

    private static readonly string[] CountedTokens =
        ["text_total_tokens", "uncached_text_input_tokens", "cached_text_input_tokens", "text_output_tokens"];

    /// A report with any malformed day is rejected whole. A date it leaves out was not reported, so it has no tokens.
    public static Dictionary<string, double?>? ParseCounts(byte[] body)
    {
        if (ProviderJson.ParseObject(body)?["data"] is not JsonArray records || records.Any(r => r is not JsonObject)) return null;
        var days = new Dictionary<string, double?>();
        foreach (var record in records.OfType<JsonObject>())
        {
            if (ProviderJson.Str(record["date"]) is not { Length: >= 10 } date || record["totals"] is not JsonObject totals ||
                Count(totals["turns"]) == null) return null;
            double? tokens = null;
            foreach (var key in CountedTokens)
            {
                if (totals[key] is null) continue;
                if (Count(totals[key]) is not { } n) return null;
                if (key == "text_total_tokens") tokens = n;
            }
            var d = date[..10];
            days[d] = days.TryGetValue(d, out var earlier) && (earlier != null || tokens != null) ? (earlier ?? 0) + (tokens ?? 0) : tokens;
        }
        return days;
    }

    private static double? Count(JsonNode? v) => ProviderJson.Num(v) is { } n && n >= 0 ? n : null;

    /// The line of a window over the read days (`offsets` days back from today), or null when no token count was reported.
    public ValuesLine? Line(string label, DateTimeOffset now, int firstOffset, int lastOffset)
    {
        double? sum = null;
        foreach (var d in Enumerable.Range(firstOffset, lastOffset - firstOffset + 1).Select(i => DateOf(now.AddDays(-i))))
            if (_days.TryGetValue(d, out var tokens) && tokens is { } t) sum = (sum ?? 0) + t;
        return sum is { } total ? new ValuesLine(label, [new MetricValue(total, MetricKind.Count, "tokens")]) : null;
    }
}
