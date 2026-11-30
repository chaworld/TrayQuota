using OpenUsage.Core.Engine;
using OpenUsage.Core.Models;
using OpenUsage.Core.Net;
using OpenUsage.Core.Providers;

namespace OpenUsage.Core.Tests;

public class RefreshBackoffTests
{
    private static readonly DateTimeOffset Now = TestCtx.Now;

    [Fact]
    public void RefusedDoublesFrom5MinutesUpToAnHour()
    {
        RefreshBackoff? b = null;
        var waits = new List<double>();
        for (var i = 0; i < 6; i++)
        {
            b = RefreshBackoff.After(new RefreshFailure("x", FailureKind.Refused), b, Now);
            waits.Add((b.RetryAt - Now).TotalSeconds);
        }
        Assert.Equal([300, 600, 1200, 2400, 3600, 3600], waits);
        Assert.False(b!.ProviderAsked);
    }

    [Fact]
    public void RateLimitRetryAfterIsCappedAtAnHourAndHoldsForcedRefreshes()
    {
        var failure = RefreshFailure.From(ProviderException.RateLimited(TimeSpan.FromSeconds(7200)));
        var b = RefreshBackoff.After(failure, null, Now);
        Assert.Equal(3600, (b.RetryAt - Now).TotalSeconds);
        Assert.True(b.Holds(Now, forced: true));
    }

    [Fact]
    public void RateLimitWithoutRetryAfterUsesTheDelay()
    {
        var b = RefreshBackoff.After(new RefreshFailure("x", FailureKind.RateLimited), new RefreshBackoff(1, Now, false, ""), Now);
        Assert.Equal(600, (b.RetryAt - Now).TotalSeconds);
        Assert.Equal(2, b.Failures);
    }

    [Fact]
    public void OfflineAndUnreachableKeepTheFailureCount()
    {
        var prev = new RefreshBackoff(3, Now, false, "");
        foreach (var kind in new[] { FailureKind.Offline, FailureKind.Unreachable })
        {
            var b = RefreshBackoff.After(new RefreshFailure("x", kind), prev, Now);
            Assert.Equal(3, b.Failures);
            Assert.Equal(300, (b.RetryAt - Now).TotalSeconds);
        }
    }

    [Fact]
    public void ForcedRefreshSkipsARefusedBackoff()
    {
        var b = RefreshBackoff.After(new RefreshFailure("x", FailureKind.Refused), null, Now);
        Assert.True(b.Holds(Now, forced: false));
        Assert.False(b.Holds(Now, forced: true));
        Assert.False(b.Holds(b.RetryAt, forced: false));
    }

    [Fact]
    public void ErrorsMapToFailureKinds()
    {
        Assert.Equal(FailureKind.Offline, RefreshFailure.From(new ProviderException(ProviderErrorKind.Offline, "o")).Kind);
        Assert.Equal(FailureKind.Unreachable, RefreshFailure.From(new ProviderException(ProviderErrorKind.Unreachable, "u")).Kind);
        Assert.Equal(FailureKind.Refused, RefreshFailure.From(ProviderException.SignInExpired(ProviderKind.Claude)).Kind);
        Assert.Equal(FailureKind.Refused, RefreshFailure.From(new InvalidOperationException()).Kind);
    }
}

/// A provider whose reads are scripted per call.
internal sealed class ScriptedProvider(ProviderKind kind, Func<ProviderContext, CancellationToken, Task<ProviderSnapshot>> read) : IUsageProvider
{
    public int Reads;
    public ProviderKind Kind => kind;
    public IReadOnlyList<MetricDescriptor> Descriptors(Account account) => [MetricDescriptor.Limit("session", "Session")];
    public Task<ProviderSnapshot> ReadAsync(ProviderContext ctx, CancellationToken ct) { Interlocked.Increment(ref Reads); return read(ctx, ct); }
}

public class RefreshEngineTests
{
    private static ProviderSnapshot Snap(ProviderContext ctx) =>
        ctx.Snapshot("Pro", [new ProgressLine("Session", 40, 100, ProgressFormat.Percent)]);

    private static (RefreshEngine Engine, ScriptedProvider Provider, Account Account) Make(
        Func<ProviderContext, CancellationToken, Task<ProviderSnapshot>> read, Func<DateTimeOffset>? now = null,
        TimeSpan? timeout = null, TimeSpan[]? offline = null, IRateLimitWindows? windows = null, ProviderKind kind = ProviderKind.Cursor)
    {
        var provider = new ScriptedProvider(kind, read);
        var account = TestCtx.AccountOf(kind);
        var creds = new MemoryCredentials(TestCtx.OAuth());
        var engine = new RefreshEngine(new FakeHttp(), _ => creds, new MemorySnapshots(), windows ?? new MemoryRateLimitWindows(),
            now ?? (() => TestCtx.Now), timeout, offline ?? [], _ => provider);
        engine.Apply([account]);
        return (engine, provider, account);
    }

    [Fact]
    public async Task ReadsThenServesTheCacheForFiveMinutes()
    {
        var now = TestCtx.Now;
        var (engine, provider, account) = Make((ctx, _) => Task.FromResult(Snap(ctx)), () => now);
        Assert.Equal(RefreshOutcome.Refreshed, await engine.RefreshAsync(account.CardId));
        now += TimeSpan.FromMinutes(4);
        Assert.Equal(RefreshOutcome.CacheHit, await engine.RefreshAsync(account.CardId));
        Assert.Equal(RefreshOutcome.Refreshed, await engine.RefreshAsync(account.CardId, force: true));
        Assert.Equal(2, provider.Reads);
    }

    [Fact]
    public async Task AFailureKeepsTheLastSnapshotAndBacksOff()
    {
        var fail = false;
        var now = TestCtx.Now;
        var (engine, provider, account) = Make((ctx, _) => fail ? throw ProviderException.SignInExpired(ProviderKind.Cursor) : Task.FromResult(Snap(ctx)), () => now);
        await engine.RefreshAsync(account.CardId);
        fail = true;
        now += TimeSpan.FromMinutes(6);
        Assert.Equal(RefreshOutcome.Failed, await engine.RefreshAsync(account.CardId));
        Assert.NotNull(engine.Snapshot(account.CardId));
        Assert.Contains("sign-in expired", engine.Problem(account.CardId));
        Assert.Equal(RefreshOutcome.BackedOff, await engine.RefreshAsync(account.CardId));
        Assert.Equal(2, provider.Reads);
    }

    [Fact]
    public async Task OfflineRetriesWithinTheSameRefresh()
    {
        var calls = 0;
        var (engine, provider, account) = Make((ctx, _) => ++calls < 3
            ? throw new ProviderException(ProviderErrorKind.Offline, "offline")
            : Task.FromResult(Snap(ctx)), offline: [TimeSpan.FromMilliseconds(1), TimeSpan.FromMilliseconds(1), TimeSpan.FromMilliseconds(1)]);
        Assert.Equal(RefreshOutcome.Refreshed, await engine.RefreshAsync(account.CardId));
        Assert.Equal(3, provider.Reads);
    }

    [Fact]
    public async Task AReadPastTheDeadlineTimesOut()
    {
        var (engine, _, account) = Make(async (ctx, ct) => { await Task.Delay(Timeout.Infinite, CancellationToken.None); return Snap(ctx); },
            timeout: TimeSpan.FromMilliseconds(50));
        Assert.Equal(RefreshOutcome.Failed, await engine.RefreshAsync(account.CardId));
        Assert.Equal("Refresh timed out after 0s", engine.Backoff(account.CardId)!.Message);
    }

    [Fact]
    public async Task ClaudeRateLimitWindowPersistsPerLoginAndBlocksReads()
    {
        var windows = new MemoryRateLimitWindows();
        var (engine, provider, account) = Make((_, _) => throw ProviderException.RateLimited(TimeSpan.FromSeconds(30)), windows: windows, kind: ProviderKind.Claude);
        Assert.Equal(RefreshOutcome.Failed, await engine.RefreshAsync(account.CardId));
        var key = "claude:" + account.Id.ToString("N");
        Assert.Equal(300, (windows.Get(key)!.Until - TestCtx.Now).TotalSeconds);
        // A second engine (a relaunch) reads the same window and doesn't call Claude.
        var (engine2, provider2, account2) = Make((_, _) => throw new InvalidOperationException(), windows: windows, kind: ProviderKind.Claude);
        Assert.Equal(RefreshOutcome.Failed, await engine2.RefreshAsync(account2.CardId, force: true));
        Assert.Equal(0, provider2.Reads);
        Assert.True(engine2.Backoff(account2.CardId)!.ProviderAsked);
    }

    [Fact]
    public async Task RemovingAnAccountDropsItsSnapshot()
    {
        var (engine, _, account) = Make((ctx, _) => Task.FromResult(Snap(ctx)));
        await engine.RefreshAsync(account.CardId);
        engine.Apply([]);
        Assert.Null(engine.Snapshot(account.CardId));
    }
}

public class OAuthHelperTests
{
    private static RefreshGrant Grant(Func<int, OAuthGrant> grant, List<string> calls) => (refresh, _, now, _) =>
    {
        calls.Add(refresh);
        return Task.FromResult(grant(calls.Count));
    };

    [Fact]
    public async Task RenewsFourMinutesBeforeExpiry()
    {
        var account = TestCtx.AccountOf(ProviderKind.Claude);
        var cred = TestCtx.OAuth(expiresAt: TestCtx.Now.AddMinutes(4));
        var (ctx, creds) = TestCtx.For(account, cred, new FakeHttp());
        var calls = new List<string>();
        var t = await ctx.OAuth.FreshTokensAsync(cred, Grant(_ => new("new", "r2", TestCtx.Now.AddHours(8)), calls), default);
        Assert.Equal("new", t.AccessToken);
        Assert.Equal("new", ((OAuthCredential)creds.Credential!).Tokens.AccessToken);
        Assert.Equal(["refresh"], calls);
    }

    [Fact]
    public async Task A401RenewsOnceAndRetries()
    {
        var account = TestCtx.AccountOf(ProviderKind.Claude);
        var cred = TestCtx.OAuth();
        var (ctx, _) = TestCtx.For(account, cred, new FakeHttp());
        var calls = new List<string>();
        var seen = new List<string>();
        var (tokens, response) = await ctx.OAuth.AuthorizedReadAsync(cred, Grant(_ => new("new", null, null), calls),
            t => { seen.Add(t.AccessToken); return Task.FromResult(new HttpResult(t.AccessToken == "new" ? 200 : 401, new Dictionary<string, string>(), [])); }, default);
        Assert.Equal(200, response.Status);
        Assert.Equal(["access", "new"], seen);
        Assert.Equal("refresh", tokens.RefreshToken);
    }

    [Fact]
    public async Task ASecond401IsAnExpiredSignIn()
    {
        var account = TestCtx.AccountOf(ProviderKind.Claude);
        var cred = TestCtx.OAuth();
        var (ctx, _) = TestCtx.For(account, cred, new FakeHttp());
        var (_, response) = await ctx.OAuth.AuthorizedReadAsync(cred, Grant(_ => new("new", null, null), []),
            _ => Task.FromResult(new HttpResult(401, new Dictionary<string, string>(), [])), default);
        var e = Assert.Throws<ProviderException>(() => ProviderException.RequireSuccess(response, ProviderKind.Claude));
        Assert.Equal(ProviderErrorKind.SignInExpired, e.Kind);
    }

    [Fact]
    public async Task AFailedEarlyRenewalKeepsTheValidToken()
    {
        var account = TestCtx.AccountOf(ProviderKind.Claude);
        var cred = TestCtx.OAuth(expiresAt: TestCtx.Now.AddMinutes(3));
        var (ctx, _) = TestCtx.For(account, cred, new FakeHttp());
        RefreshGrant failing = (_, _, _, _) => throw ProviderException.Failed(503);
        var t = await ctx.OAuth.FreshTokensAsync(cred, failing, default);
        Assert.Equal("access", t.AccessToken);
    }
}
