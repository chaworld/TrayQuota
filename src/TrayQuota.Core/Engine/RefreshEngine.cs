using TrayQuota.Core.Dashboard;
using TrayQuota.Core.Models;
using TrayQuota.Core.Net;
using TrayQuota.Core.Providers;
using TrayQuota.Core.Storage;

namespace TrayQuota.Core.Engine;

public interface ISnapshotStore
{
    IReadOnlyDictionary<string, ProviderSnapshot> All { get; }
    void Set(ProviderSnapshot snapshot);
    void Retain(IEnumerable<string> cardIds);
}

public sealed class MemorySnapshots : ISnapshotStore
{
    private readonly Dictionary<string, ProviderSnapshot> _s = new();
    public IReadOnlyDictionary<string, ProviderSnapshot> All { get { lock (_s) return new Dictionary<string, ProviderSnapshot>(_s); } }
    public void Set(ProviderSnapshot snapshot) { lock (_s) _s[snapshot.CardId] = snapshot; }
    public void Retain(IEnumerable<string> cardIds) { var k = cardIds.ToHashSet(); lock (_s) foreach (var id in _s.Keys.Where(x => !k.Contains(x)).ToList()) _s.Remove(id); }
}

public sealed class SnapshotCacheStore(SnapshotCache cache) : ISnapshotStore
{
    public IReadOnlyDictionary<string, ProviderSnapshot> All => cache.All;
    public void Set(ProviderSnapshot snapshot) => cache.Set(snapshot);
    public void Retain(IEnumerable<string> cardIds) => cache.Retain(cardIds);
}

/// Claude's rate-limit window, kept across relaunches per login identity (port of ClaudeSession.swift).
public sealed record RateLimitWindow(DateTimeOffset Until, int Strikes);

public interface IRateLimitWindows
{
    RateLimitWindow? Get(string key);
    void Set(string key, RateLimitWindow? window);
}

public sealed class MemoryRateLimitWindows : IRateLimitWindows
{
    private readonly Dictionary<string, RateLimitWindow> _w = new();
    public RateLimitWindow? Get(string key) { lock (_w) return _w.GetValueOrDefault(key); }
    public void Set(string key, RateLimitWindow? window) { lock (_w) { if (window == null) _w.Remove(key); else _w[key] = window; } }
}

public sealed class FileRateLimitWindows : IRateLimitWindows
{
    private readonly object _gate = new();
    private readonly Dictionary<string, RateLimitWindow> _w = JsonFile.Read<Dictionary<string, RateLimitWindow>>(AppPaths.ClaudeRateLimits) ?? new();
    public RateLimitWindow? Get(string key) { lock (_gate) return _w.GetValueOrDefault(key); }
    public void Set(string key, RateLimitWindow? window)
    {
        lock (_gate)
        {
            if (window == null) { if (!_w.Remove(key)) return; }
            else _w[key] = window;
            JsonFile.Write(AppPaths.ClaudeRateLimits, _w);
        }
    }
}

public enum RefreshOutcome { Refreshed, Failed, CacheHit, Skipped, BackedOff }

/// One account's provider, its memory and its OAuth helper. Replaced (never mutated) when the account changes.
public sealed class AccountRuntime
{
    public required Account Account { get; init; }
    public required IUsageProvider Provider { get; init; }
    public required ICredentialAccess Credentials { get; init; }
    public required OAuthHelper OAuth { get; init; }
    public ProviderState State { get; } = new();
}

/// Port of WidgetDataStore's refresh: cache hits, backoff, one read in flight per account, a hard deadline,
/// quick retries while offline, the last good snapshot kept on failure.
public sealed class RefreshEngine
{
    private readonly object _gate = new();
    private readonly IHttp _http;
    private readonly Func<Guid, ICredentialAccess> _credentials;
    private readonly ISnapshotStore _store;
    private readonly IRateLimitWindows _windows;
    private readonly Func<DateTimeOffset> _now;
    private readonly TimeSpan _timeout;
    private readonly TimeSpan[] _offlineDelays;
    private readonly Func<ProviderKind, IUsageProvider> _providers;
    private readonly Dictionary<string, AccountRuntime> _runtimes = new();
    private readonly Dictionary<string, ProviderSnapshot> _snapshots;
    private readonly Dictionary<string, RefreshBackoff> _backoffs = new();
    private readonly Dictionary<string, Task<(ProviderSnapshot? Snapshot, RefreshFailure? Failure)>> _inFlight = new();
    private List<Account> _accounts = [];

    public event Action? Changed;
    public DateTimeOffset? LastRefreshAt { get; private set; }

    public RefreshEngine(IHttp http, Func<Guid, ICredentialAccess> credentials, ISnapshotStore store, IRateLimitWindows windows,
        Func<DateTimeOffset>? now = null, TimeSpan? timeout = null, TimeSpan[]? offlineDelays = null, Func<ProviderKind, IUsageProvider>? providers = null)
    {
        _http = http;
        _credentials = credentials;
        _store = store;
        _windows = windows;
        _now = now ?? (() => DateTimeOffset.UtcNow);
        _timeout = timeout ?? RefreshSetting.ProviderTimeout;
        _offlineDelays = offlineDelays ?? RefreshSetting.OfflineRetryDelays;
        _providers = providers ?? ProviderCatalog.Provider;
        _snapshots = new Dictionary<string, ProviderSnapshot>(store.All);
    }

    public IReadOnlyList<Account> Accounts { get { lock (_gate) return _accounts.ToList(); } }
    public ProviderSnapshot? Snapshot(string cardId) { lock (_gate) return _snapshots.GetValueOrDefault(cardId); }
    public RefreshBackoff? Backoff(string cardId) { lock (_gate) return _backoffs.GetValueOrDefault(cardId); }
    public bool IsRefreshing(string cardId) { lock (_gate) return _inFlight.ContainsKey(cardId); }
    public AccountRuntime? Runtime(string cardId) { lock (_gate) return _runtimes.GetValueOrDefault(cardId); }

    /// Swaps runtimes in place for the current accounts; drops removed accounts' snapshots and backoffs.
    public void Apply(IReadOnlyList<Account> accounts)
    {
        lock (_gate)
        {
            _accounts = accounts.ToList();
            var ids = accounts.Select(a => a.CardId).ToHashSet();
            foreach (var a in accounts)
            {
                if (_runtimes.TryGetValue(a.CardId, out var rt) && rt.Account == a) continue;
                var creds = _credentials(a.Id);
                _runtimes[a.CardId] = new AccountRuntime
                {
                    Account = a, Provider = _providers(a.Kind), Credentials = creds, OAuth = new OAuthHelper(a, creds, _http, _now),
                };
            }
            foreach (var gone in _runtimes.Keys.Where(k => !ids.Contains(k)).ToList()) _runtimes.Remove(gone);
            foreach (var gone in _snapshots.Keys.Where(k => !ids.Contains(k)).ToList()) _snapshots.Remove(gone);
            foreach (var gone in _backoffs.Keys.Where(k => !ids.Contains(k)).ToList()) _backoffs.Remove(gone);
        }
        _store.Retain(accounts.Select(a => a.CardId));
        Changed?.Invoke();
    }

    /// A new credential: fresh provider memory, no backoff.
    public void Reset(string cardId)
    {
        lock (_gate)
        {
            _backoffs.Remove(cardId);
            if (_runtimes.TryGetValue(cardId, out var rt))
            {
                var creds = _credentials(rt.Account.Id);
                _runtimes[cardId] = new AccountRuntime
                {
                    Account = rt.Account, Provider = rt.Provider, Credentials = creds, OAuth = new OAuthHelper(rt.Account, creds, _http, _now),
                };
            }
        }
        Changed?.Invoke();
    }

    /// Installs a validated sign-in's first snapshot (the add-account sheet reads once to validate).
    public void Seed(ProviderSnapshot snapshot)
    {
        lock (_gate) { _backoffs.Remove(snapshot.CardId); _snapshots[snapshot.CardId] = snapshot; }
        _store.Set(snapshot);
        Changed?.Invoke();
    }

    public async Task<IReadOnlyList<RefreshOutcome>> RefreshAllAsync(bool force = false, CancellationToken ct = default)
    {
        var ids = Accounts.Select(a => a.CardId).ToList();
        AppLog.Info($"refresh batch start ({ids.Count} accounts, force={force})");
        var outcomes = await Task.WhenAll(ids.Select(id => RefreshAsync(id, force, ct))).ConfigureAwait(false);
        LastRefreshAt = _now();
        AppLog.Info($"refresh batch end ({outcomes.Count(o => o == RefreshOutcome.Refreshed)} ok / {outcomes.Count(o => o == RefreshOutcome.Failed)} failed / "
            + $"{outcomes.Count(o => o == RefreshOutcome.CacheHit)} cached / {outcomes.Count(o => o == RefreshOutcome.BackedOff)} backed off)");
        Changed?.Invoke();
        return outcomes;
    }

    public async Task<RefreshOutcome> RefreshAsync(string cardId, bool force = false, CancellationToken ct = default)
    {
        Task<(ProviderSnapshot?, RefreshFailure?)> work;
        AccountRuntime runtime;
        lock (_gate)
        {
            var now = _now();
            if (!force && _snapshots.TryGetValue(cardId, out var shown) && now - shown.RefreshedAt >= TimeSpan.Zero && now - shown.RefreshedAt < RefreshSetting.Interval)
                return RefreshOutcome.CacheHit;
            if (_backoffs.TryGetValue(cardId, out var b) && b.Holds(now, force))
            {
                AppLog.Debug($"backoff skip {cardId} ({(int)(b.RetryAt - now).TotalSeconds}s left)");
                return RefreshOutcome.BackedOff;
            }
            if (_inFlight.TryGetValue(cardId, out var running))
            {
                if (!force) return RefreshOutcome.Skipped;
                work = running;
                runtime = _runtimes[cardId];
                goto Join;
            }
            if (!_runtimes.TryGetValue(cardId, out runtime!)) return RefreshOutcome.Skipped;
            work = Run(runtime, force, ct);
            _inFlight[cardId] = work;
        }
        Changed?.Invoke();
    Join:
        var (snapshot, failure) = await work.ConfigureAwait(false);
        lock (_gate)
        {
            if (_inFlight.TryGetValue(cardId, out var w) && w == work) _inFlight.Remove(cardId);
            if (!_runtimes.TryGetValue(cardId, out var current) || current != runtime)
            {
                AppLog.Debug($"dropped {cardId} refresh; the account changed");
                return RefreshOutcome.Skipped;
            }
        }
        RefreshOutcome outcome;
        if (failure != null)
        {
            lock (_gate)
            {
                var backoff = RefreshBackoff.After(failure, _backoffs.GetValueOrDefault(cardId), _now());
                _backoffs[cardId] = backoff;
                AppLog.Warn($"{cardId} failed: {failure.Message} Next try in {(int)(backoff.RetryAt - _now()).TotalSeconds}s.");
            }
            outcome = RefreshOutcome.Failed;
        }
        else if (snapshot != null)
        {
            lock (_gate) { _backoffs.Remove(cardId); _snapshots[cardId] = snapshot; }
            _store.Set(snapshot);
            AppLog.Info($"{cardId} ok");
            outcome = RefreshOutcome.Refreshed;
        }
        else outcome = RefreshOutcome.Skipped;
        Changed?.Invoke();
        return outcome;
    }

    private Task<(ProviderSnapshot?, RefreshFailure?)> Run(AccountRuntime rt, bool forced, CancellationToken ct) => Task.Run(async () =>
    {
        var queue = new Queue<TimeSpan>(_offlineDelays);
        while (true)
        {
            var (snapshot, failure) = await ReadOnce(rt, forced, ct).ConfigureAwait(false);
            if (failure is not { Kind: FailureKind.Offline } || !queue.TryDequeue(out var delay) || ct.IsCancellationRequested)
                return (snapshot, failure);
            AppLog.Warn($"{rt.Account.CardId} offline: {failure.Message} Retrying in {(int)Math.Ceiling(delay.TotalSeconds)}s.");
            try { await Task.Delay(delay, ct).ConfigureAwait(false); } catch (OperationCanceledException) { return (snapshot, failure); }
        }
    }, CancellationToken.None);

    private async Task<(ProviderSnapshot?, RefreshFailure?)> ReadOnce(AccountRuntime rt, bool forced, CancellationToken ct)
    {
        var windowKey = rt.Account.Kind == ProviderKind.Claude ? await ClaudeWindowKey(rt, ct).ConfigureAwait(false) : null;
        if (windowKey != null && _windows.Get(windowKey) is { } window && window.Until > _now())
            return (null, new RefreshFailure("Claude asked TrayQuota to wait before asking again.", FailureKind.RateLimited, window.Until - _now()));

        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(_timeout);
        var ctx = new ProviderContext
        {
            Account = rt.Account, Http = _http, Credentials = rt.Credentials, State = rt.State, OAuth = rt.OAuth,
            Now = _now, Forced = forced, LastSnapshot = Snapshot(rt.Account.CardId),
        };
        var timer = Task.Delay(_timeout, ct);
        try
        {
            var read = Task.Run(() => rt.Provider.ReadAsync(ctx, deadline.Token), CancellationToken.None);
            var first = await Task.WhenAny(read, timer).ConfigureAwait(false);
            if (first != read)
            {
                deadline.Cancel();
                _ = read.ContinueWith(t => _ = t.Exception, TaskScheduler.Default);
                if (ct.IsCancellationRequested) return (null, null);
                return (null, new RefreshFailure($"Refresh timed out after {(int)_timeout.TotalSeconds}s", FailureKind.Refused));
            }
            var snapshot = await read.ConfigureAwait(false);
            if (windowKey != null) _windows.Set(windowKey, null);
            return (snapshot, null);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { return (null, null); }
        catch (OperationCanceledException) { return (null, new RefreshFailure($"Refresh timed out after {(int)_timeout.TotalSeconds}s", FailureKind.Refused)); }
        catch (Exception e)
        {
            var failure = RefreshFailure.From(e);
            if (windowKey != null && failure.Kind == FailureKind.RateLimited)
            {
                var strikes = (_windows.Get(windowKey)?.Strikes ?? 0) + 1;
                var wait = TimeSpan.FromTicks(Math.Max((failure.RetryAfter ?? TimeSpan.Zero).Ticks, RefreshBackoff.Delay(strikes).Ticks));
                _windows.Set(windowKey, new RateLimitWindow(_now() + wait, strikes));
                failure = failure with { RetryAfter = wait };
            }
            return (null, failure);
        }
    }

    private static async Task<string?> ClaudeWindowKey(AccountRuntime rt, CancellationToken ct)
    {
        try
        {
            var c = await rt.Credentials.LoadAsync(ct).ConfigureAwait(false);
            return c?.Identity is { } id ? "claude:" + id : "claude:" + rt.Account.Id.ToString("N");
        }
        catch (Exception e) when (e is not OperationCanceledException) { return "claude:" + rt.Account.Id.ToString("N"); }
    }

    /// The account's error, not counting a provider's own wait (port of problem(for:)).
    public string? Problem(string cardId)
    {
        lock (_gate)
        {
            if (!_backoffs.TryGetValue(cardId, out var b)) return null;
            if (!b.ProviderAsked) return Formatters.Text(b.Message);
            var now = _now();
            var name = _runtimes.GetValueOrDefault(cardId)?.Account.Kind.DisplayName() ?? Formatters.L("The provider", "服務");
            if (now < b.RetryAt) return Formatters.L($"{name} asked TrayQuota to wait. Retrying at {Formatters.CompactClock(b.RetryAt, now)}.", $"{name} 要求 TrayQuota 稍候,將於 {Formatters.CompactClock(b.RetryAt, now)} 重試。");
            if (_snapshots.TryGetValue(cardId, out var s) && s.IsStale(now) && Formatters.Duration(s.RefreshedAt, now) is { } d) return Formatters.L($"Last updated {d} ago", $"{d}前更新");
            return Formatters.L("Waiting to retry after a rate limit.", "遇到速率限制,等待重試中。");
        }
    }

    /// Runs a refresh pass now and then every interval until cancelled.
    public async Task RunAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try { await RefreshAllAsync(false, ct).ConfigureAwait(false); }
            catch (Exception e) when (e is not OperationCanceledException) { AppLog.Error($"refresh pass failed: {(e is ProviderException ? e.Message : e.GetType().Name)}"); }
            try { await Task.Delay(RefreshSetting.Interval, ct).ConfigureAwait(false); } catch (OperationCanceledException) { return; }
        }
    }
}
