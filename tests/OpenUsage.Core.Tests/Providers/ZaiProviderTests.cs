using OpenUsage.Core.Models;
using OpenUsage.Core.Net;
using OpenUsage.Core.Providers;
using OpenUsage.Core.Providers.Zai;
using Xunit;

namespace OpenUsage.Core.Tests;

public class ZaiProviderTests
{
    private const string QuotaUrl = "https://api.z.ai/api/monitor/usage/quota/limit";
    private const string SubscriptionUrl = "https://api.z.ai/api/biz/subscription/list";
    private const string ResetsUrl = "https://api.z.ai/api/biz/customer-package-reset/list";
    private static readonly Account Acct = TestCtx.AccountOf(ProviderKind.Zai, "Z.ai Account");
    /// 2026-11-04 00:00 UTC.
    private static readonly DateTimeOffset Now = new(2026, 11, 4, 0, 0, 0, TimeSpan.Zero);

    private const string LiveQuota = """
        {"code":200,"msg":"Operation successful","data":{"limits":[
          {"type":"TOKENS_LIMIT","unit":3,"number":5,"percentage":17,"nextResetTime":1782724971179},
          {"type":"TOKENS_LIMIT","unit":6,"number":1,"percentage":3,"nextResetTime":1783305486997},
          {"type":"TIME_LIMIT","unit":5,"number":1,"usage":1000,"currentValue":0,"remaining":1000,"percentage":0,"nextResetTime":1785292686976}
        ],"level":"pro"},"success":true}
        """;

    private const string CreditQuota = """
        {"code":200,"data":{"limits":[
          {"type":"CREDIT_LIMIT","unit":3,"number":5,"usage":2000,"currentValue":0,"remaining":2000,"percentage":0},
          {"type":"CREDIT_LIMIT","unit":6,"number":1,"usage":10000,"currentValue":9855,"remaining":145,"percentage":98,"nextResetTime":1786685679998}
        ],"level":"lite"},"success":true}
        """;

    private const string Subscription = """{"code":200,"data":[{"productName":"GLM Coding Pro","status":"VALID"}],"success":true}""";

    /// Session record 11 and Weekly record 21 share an expiry; 13 is spent and 14 has expired. Expiries are UTC+8.
    private const string ResetList = """
        {"code":200,"success":true,"data":{
          "fiveHourResets":[
            {"recordId":12,"available":true,"expireTime":"2026-11-10 08:00:00","grantType":"GLOBAL"},
            {"recordId":11,"available":true,"expireTime":"2026-11-06 20:00:00","grantType":"GLOBAL"},
            {"recordId":13,"available":false,"expireTime":"2026-11-07 08:00:00","grantType":"GLOBAL"},
            {"recordId":14,"available":true,"expireTime":"2026-11-03 08:00:00","grantType":"GLOBAL"}],
          "weekResets":[{"recordId":21,"available":true,"expireTime":"2026-11-06 20:00:00","grantType":"GLOBAL"}]}}
        """;

    private static FakeHttp Route(string quota = LiveQuota, string resets = ResetList) =>
        new FakeHttp().On(QuotaUrl, 200, quota).On(SubscriptionUrl, 200, Subscription).On(ResetsUrl, 200, resets);

    private static Task<ProviderSnapshot> Read(FakeHttp http, DateTimeOffset? now = null, ProviderState? state = null, bool forced = false)
    {
        var (ctx, _) = TestCtx.For(Acct, new ApiKeyCredential("zai-key"), http, now ?? Now, forced, state);
        return new ZaiProvider().ReadAsync(ctx, default);
    }

    [Fact]
    public async Task MapsLiveResponseToSessionWeeklyWebSearchesAndResets()
    {
        var http = Route();
        var snap = await Read(http);

        Assert.Equal("GLM Coding Pro", snap.Plan);
        var session = TestCtx.Line<ProgressLine>(snap, "Session");
        Assert.Equal(17, session.Used);
        Assert.Equal(5L * 3600 * 1000, session.PeriodDurationMs);
        Assert.Equal(DateTimeOffset.FromUnixTimeMilliseconds(1782724971179), session.ResetsAt);
        var weekly = TestCtx.Line<ProgressLine>(snap, "Weekly");
        Assert.Equal((3.0, 7L * 24 * 3600 * 1000), (weekly.Used, weekly.PeriodDurationMs));
        var web = TestCtx.Line<ProgressLine>(snap, "Web Searches");
        Assert.Equal((0.0, 1000.0), (web.Used, web.Limit));
        Assert.Equal(ProgressFormat.Count("searches"), web.Format);
        Assert.Equal(30L * 24 * 3600 * 1000, web.PeriodDurationMs);
        Assert.Equal(["Session", "Weekly", "Web Searches", "Rate Limit Resets"], snap.Lines.Select(l => l.Label).ToArray());
        Assert.Equal("Bearer zai-key", http.Requests[0].Headers!["Authorization"]);
        var d = new ZaiProvider().Descriptors(Acct);
        Assert.Equal(["session", "weekly", "webSearches", "rateLimitResets"], d.Select(x => x.Key).ToArray());
        Assert.True(d[3].IsResetCount);
    }

    [Fact]
    public async Task CreditLimitTypeAndUnreportedResetAreMapped()
    {
        var snap = await Read(Route(CreditQuota));
        var session = TestCtx.Line<ProgressLine>(snap, "Session");
        Assert.Equal(0, session.Used);
        Assert.Null(session.ResetsAt);
        Assert.Equal(98, TestCtx.Line<ProgressLine>(snap, "Weekly").Used);
        Assert.Null(snap.Line("Web Searches"));
    }

    [Fact]
    public async Task BankedResetsShowCountAndExpiriesOnly()
    {
        var snap = await Read(Route());
        var line = TestCtx.Line<ValuesLine>(snap, "Rate Limit Resets");
        Assert.Equal([new MetricValue(3, MetricKind.Count, "available")], line.Values);
        // 12:00Z on the 6th for records 11 and 21 (20:00 at UTC+8), then record 12; spent and expired ones are left out.
        Assert.Equal([new DateTimeOffset(2026, 11, 6, 12, 0, 0, TimeSpan.Zero), new DateTimeOffset(2026, 11, 6, 12, 0, 0, TimeSpan.Zero),
            new DateTimeOffset(2026, 11, 10, 0, 0, 0, TimeSpan.Zero)], line.Expiries);
    }

    [Fact]
    public async Task ResetListFailureOnlyCostsTheResetsRowAndExpiredOnesDropBetweenReads()
    {
        var failing = new FakeHttp().On(QuotaUrl, 200, LiveQuota).On(SubscriptionUrl, 200, Subscription).On(ResetsUrl, 500, "");
        var snap = await Read(failing);
        Assert.Null(snap.Line("Rate Limit Resets"));
        Assert.NotNull(snap.Line("Session"));

        var http = Route();
        var state = new ProviderState();
        var first = await Read(http, new DateTimeOffset(2026, 11, 6, 11, 50, 0, TimeSpan.Zero), state);
        Assert.Equal(3, TestCtx.Line<ValuesLine>(first, "Rate Limit Resets").Values[0].Number);
        var later = await Read(http, new DateTimeOffset(2026, 11, 6, 12, 10, 0, TimeSpan.Zero), state);
        var line = TestCtx.Line<ValuesLine>(later, "Rate Limit Resets");
        Assert.Equal(1, line.Values[0].Number);
        Assert.Single(http.Requests, r => r.Url.AbsolutePath.EndsWith("customer-package-reset/list"));
    }

    [Fact]
    public async Task EmptyLimitsAndNoCodingPlanAreHandled()
    {
        var empty = await Read(Route("""{"code":200,"data":{"limits":[]},"success":true}"""));
        Assert.Empty(empty.Lines.Where(l => l is ProgressLine));

        var e = await Assert.ThrowsAsync<ProviderException>(() =>
            Read(Route("""{"success":false,"code":1001,"msg":"You do not have an active Coding Plan"}""")));
        Assert.Equal(ProviderErrorKind.Unavailable, e.Kind);
        Assert.Contains("No active GLM Coding Plan", e.Message);
    }

    [Theory]
    [InlineData("""{"data":{"limits":[{"type":"TOKENS_LIMIT","unit":3,"number":0,"percentage":1}]}}""")]
    [InlineData("""{"data":{"limits":[{"type":"TOKENS_LIMIT","unit":3,"number":5}]}}""")]
    [InlineData("""{"data":{"limits":[{"type":"TIME_LIMIT","usage":-1,"currentValue":0}]}}""")]
    [InlineData("""{"data":"nope"}""")]
    [InlineData("""{"success":true}""")]
    public async Task MalformedQuotaIsInvalidResponse(string quota)
    {
        var e = await Assert.ThrowsAsync<ProviderException>(() => Read(Route(quota)));
        Assert.Equal(ProviderErrorKind.InvalidResponse, e.Kind);
    }

    [Fact]
    public async Task RejectedKeyInBodyOrStatusAndRateLimitAreClassified()
    {
        var body401 = await Assert.ThrowsAsync<ProviderException>(() => Read(Route("""{"success":false,"code":401,"msg":"token expired"}""")));
        Assert.Equal(ProviderErrorKind.KeyRejected, body401.Kind);

        var status401 = await Assert.ThrowsAsync<ProviderException>(() => Read(new FakeHttp().On(QuotaUrl, 401, "{}")));
        Assert.Equal(ProviderErrorKind.KeyRejected, status401.Kind);

        var limited = await Assert.ThrowsAsync<ProviderException>(() =>
            Read(new FakeHttp().On(QuotaUrl, 429, "", new Dictionary<string, string> { ["retry-after"] = "60" })));
        Assert.Equal((ProviderErrorKind.RateLimited, TimeSpan.FromSeconds(60)), (limited.Kind, limited.RetryAfter));
    }

    [Theory]
    [InlineData("""{"success":true,"data":{"fiveHourResets":[{"recordId":1,"available":true,"expireTime":"2026-11-06T20:00:00Z","grantType":"G"}]}}""")]
    [InlineData("""{"success":true,"data":{"weekResets":[{"available":true,"expireTime":"2026-11-06 20:00:00","grantType":"G"}]}}""")]
    [InlineData("""{"success":true,"data":{"weekResets":[{"recordId":1,"available":true,"expireTime":"2026-11-06 20:00:00","grantType":""}]}}""")]
    [InlineData("""{"success":false,"msg":"error","data":null}""")]
    public async Task UnreadableResetListOnlyDropsTheRow(string resets)
    {
        var snap = await Read(Route(LiveQuota, resets));
        Assert.Null(snap.Line("Rate Limit Resets"));
        Assert.NotNull(snap.Line("Weekly"));
    }

    [Fact]
    public async Task LoginNamesTheAccountAfterTheProviderAndRejectsABadKey()
    {
        var ui = new FakeLoginUi();
        ui.Answers.Enqueue(" zai-key ");
        var result = await new ZaiLogin(Route()).LoginAsync(ui, default);
        Assert.Equal("Z.ai Account", result.Label);
        Assert.Equal(new ApiKeyCredential("zai-key"), result.Credential);

        var ui2 = new FakeLoginUi();
        ui2.Answers.Enqueue("bad");
        var e = await Assert.ThrowsAsync<ProviderException>(() => new ZaiLogin(new FakeHttp().On(QuotaUrl, 401, "{}")).LoginAsync(ui2, default));
        Assert.Equal(ProviderErrorKind.Unavailable, e.Kind);
    }
}

