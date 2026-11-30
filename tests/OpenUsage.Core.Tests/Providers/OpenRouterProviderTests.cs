using System.Text;
using OpenUsage.Core.Models;
using OpenUsage.Core.Net;
using OpenUsage.Core.Providers;
using OpenUsage.Core.Providers.OpenRouter;
using Xunit;

namespace OpenUsage.Core.Tests;

public class OpenRouterProviderTests
{
    private const string Api = "https://openrouter.ai/api/v1";
    /// Thursday 2026-10-29 11:00 UTC.
    private static readonly DateTimeOffset Now = new(2026, 10, 29, 11, 0, 0, TimeSpan.Zero);
    private static readonly Account Acct = TestCtx.AccountOf(ProviderKind.OpenRouter, "OpenRouter Account");

    private const string ManagementKey = """
        {"data":{"label":"sk-or-v1-0e6...1c96","limit":null,"limit_remaining":null,"limit_reset":null,
        "usage":0,"usage_daily":0,"usage_weekly":0,"usage_monthly":0,"byok_usage":0,"byok_usage_daily":0,"byok_usage_weekly":0,"byok_usage_monthly":0,
        "is_free_tier":false,"is_management_key":true,"is_provisioning_key":true}}
        """;

    private const string StandardKey = """
        {"data":{"label":"sk-or-v1-au7...890","limit":100,"limit_remaining":74.5,"limit_reset":"monthly",
        "usage":25.5,"usage_daily":1.5,"usage_weekly":4,"usage_monthly":12,
        "byok_usage":17.38,"byok_usage_daily":17.38,"byok_usage_weekly":17.38,"byok_usage_monthly":17.38,
        "is_free_tier":false,"is_management_key":false,"is_provisioning_key":false,
        "effective_budget":{"scope":"member","limit_usd":50,"spend_usd":32.5,"remaining_usd":17.5,"reset_interval":"weekly","include_byok":false},
        "free_model_daily_requests":{"used":12,"limit":50,"remaining":38}}}
        """;

    private static string KeysPage(int count, double daily, double weekly, double monthly)
    {
        var key = $$"""{"hash":"abc","name":"Agent","disabled":false,"limit":null,"usage":{{monthly}},"usage_daily":{{daily}},"usage_weekly":{{weekly}},"usage_monthly":{{monthly}},"byok_usage_daily":0,"byok_usage_weekly":0,"byok_usage_monthly":0}""";
        return "{\"data\":[" + string.Join(",", Enumerable.Repeat(key, count)) + "]}";
    }

    private const string Activity = """
        {"data":[
         {"date":"2026-10-28","model":"a","usage":3.25,"byok_usage_inference":0,"prompt_tokens":1000,"cached_tokens":200,"completion_tokens":300,"reasoning_tokens":50},
         {"date":"2026-10-28 00:00:00","model":"b","usage":0.75,"prompt_tokens":100,"completion_tokens":20},
         {"date":"2026-10-20","model":"a","usage":1,"prompt_tokens":10,"completion_tokens":5}]}
        """;

    private static FakeHttp Management(bool credits = true) =>
        new FakeHttp()
            .On(Api + "/key", 200, ManagementKey)
            .On(Api + "/credits", credits ? 200 : 403, credits ? """{"data":{"total_credits":100,"total_usage":22.25}}""" : """{"error":{"code":403}}""")
            .On(Api + "/keys", r => new HttpResult(200, new Dictionary<string, string>(), Encoding.UTF8.GetBytes(
                r.Url.Query.Contains("offset=0") ? KeysPage(100, 0.25, 0.5, 1) : KeysPage(1, 1.5, 4, 12))))
            .On(Api + "/activity", 200, Activity);

    private static ValuesLine V(ProviderSnapshot s, string label) => TestCtx.Line<ValuesLine>(s, label);
    private static double Dollars(ProviderSnapshot s, string label) => V(s, label).Values[0].Number;
    private static List<string> Paths(FakeHttp http) => http.Requests.Select(r => r.Url.AbsolutePath).ToList();
    private static string[] Labels(ProviderSnapshot s) => s.Lines.Select(l => l.Label).ToArray();

    [Fact]
    public async Task ManagementKeyShowsBalanceAndSpendSummedOverEveryPageOfKeys()
    {
        var http = Management();
        var (ctx, _) = TestCtx.For(Acct, new ApiKeyCredential("key"), http, Now);

        var snap = await new OpenRouterProvider().ReadAsync(ctx, default);

        Assert.Equal("Pay-as-you-go", snap.Plan);
        Assert.Equal(["Balance", "Today", "Yesterday", "This Week", "This Month", "Prior 30 Days"], Labels(snap));
        Assert.Equal(77.75, Dollars(snap, "Balance"));
        Assert.Equal(26.5, Dollars(snap, "Today"));
        Assert.Equal(54, Dollars(snap, "This Week"));
        Assert.Equal(112, Dollars(snap, "This Month"));
        Assert.Equal(4.0, Dollars(snap, "Yesterday"));
        Assert.Equal(5.0, Dollars(snap, "Prior 30 Days"));
        Assert.Equal(["/api/v1/key", "/api/v1/credits", "/api/v1/keys", "/api/v1/keys", "/api/v1/activity"], Paths(http));
        Assert.Contains("include_disabled=true&include_expired=true&offset=100", http.Requests[3].Url.Query);
        Assert.Equal("", http.Requests[4].Url.Query);
    }

    [Fact]
    public async Task ActivityIsReadOnceThenYesterdayHourlyAndOnForce()
    {
        var http = Management();
        var state = new ProviderState();
        var (c1, _) = TestCtx.For(Acct, new ApiKeyCredential("k"), http, Now, state: state);
        await new OpenRouterProvider().ReadAsync(c1, default);

        var (c2, _) = TestCtx.For(Acct, new ApiKeyCredential("k"), http, Now.AddMinutes(5), state: state);
        var snap = await new OpenRouterProvider().ReadAsync(c2, default);
        Assert.Single(http.Requests, r => r.Url.AbsolutePath == "/api/v1/activity");
        Assert.Equal(4.0, Dollars(snap, "Yesterday"));

        var (c3, _) = TestCtx.For(Acct, new ApiKeyCredential("k"), http, Now.AddMinutes(61), state: state);
        await new OpenRouterProvider().ReadAsync(c3, default);
        var activity = http.Requests.Where(r => r.Url.AbsolutePath == "/api/v1/activity").Select(r => r.Url.Query).ToList();
        Assert.Equal(["", "?date=2026-10-28"], activity);

        var (c4, _) = TestCtx.For(Acct, new ApiKeyCredential("k"), http, Now.AddMinutes(62), forced: true, state: state);
        await new OpenRouterProvider().ReadAsync(c4, default);
        Assert.Equal(3, http.Requests.Count(r => r.Url.AbsolutePath == "/api/v1/activity"));
    }

    [Fact]
    public async Task WorkspaceScopedManagementKeyHasNoBalance()
    {
        var (ctx, _) = TestCtx.For(Acct, new ApiKeyCredential("key"), Management(credits: false), Now);
        var snap = await new OpenRouterProvider().ReadAsync(ctx, default);
        Assert.Equal(["Today", "Yesterday", "This Week", "This Month", "Prior 30 Days"], Labels(snap));
    }

    [Fact]
    public async Task StandardKeyShowsItsOwnSpendLimitBudgetAndFreeRequests()
    {
        var http = new FakeHttp().On(Api + "/key", 200, StandardKey);
        var (ctx, _) = TestCtx.For(Acct, new ApiKeyCredential("key"), http, Now);

        var snap = await new OpenRouterProvider().ReadAsync(ctx, default);

        // Like upstream, the key's own lines come first and the history rows are appended after them.
        Assert.Equal(["Key Limit", "Budget", "Free Requests", "Today", "This Week", "This Month"], Labels(snap));
        Assert.Equal([new MetricValue(1.5, MetricKind.Dollars)], V(snap, "Today").Values);
        Assert.Equal(4, Dollars(snap, "This Week"));
        Assert.Equal(12, Dollars(snap, "This Month"));
        Assert.Equal(new ProgressLine("Key Limit", 25.5, 100, ProgressFormat.Dollars, new DateTimeOffset(2026, 11, 1, 0, 0, 0, TimeSpan.Zero), 31L * 86_400_000),
            TestCtx.Line<ProgressLine>(snap, "Key Limit"));
        Assert.Equal(new ProgressLine("Budget", 32.5, 50, ProgressFormat.Dollars, new DateTimeOffset(2026, 11, 2, 0, 0, 0, TimeSpan.Zero), 7L * 86_400_000),
            TestCtx.Line<ProgressLine>(snap, "Budget"));
        Assert.Equal(new ProgressLine("Free Requests", 12, 50, ProgressFormat.Count("requests"), new DateTimeOffset(2026, 10, 30, 0, 0, 0, TimeSpan.Zero), 86_400_000),
            TestCtx.Line<ProgressLine>(snap, "Free Requests"));
        Assert.Equal(["/api/v1/key"], Paths(http));
        Assert.Equal(["balance", "today", "yesterday", "week", "month", "prior30", "keyLimit", "budget", "freeRequests"],
            new OpenRouterProvider().Descriptors(Acct).Select(d => d.Key).ToArray());
        Assert.True(new OpenRouterProvider().Descriptors(Acct).Single(d => d.Key == "yesterday").IsTimeRange);
    }

    [Fact]
    public async Task KeyLimitWithoutResetAndKeyWithoutLimitHaveNoResetOrRow()
    {
        const string key = """{"data":{"is_management_key":false,"usage_daily":0,"usage_weekly":0,"usage_monthly":0,"limit":10,"limit_remaining":7.5,"limit_reset":null}}""";
        var (c1, _) = TestCtx.For(Acct, new ApiKeyCredential("k"), new FakeHttp().On(Api + "/key", 200, key), Now);
        var snap = await new OpenRouterProvider().ReadAsync(c1, default);
        var limit = TestCtx.Line<ProgressLine>(snap, "Key Limit");
        Assert.Equal((2.5, 10.0), (limit.Used, limit.Limit));
        Assert.Null(limit.ResetsAt);
        Assert.Null(limit.PeriodDurationMs);
        Assert.Equal(0, Dollars(snap, "Today"));

        const string noLimit = """{"data":{"is_management_key":false,"usage_daily":0,"usage_weekly":0,"usage_monthly":0,"limit":null,"limit_remaining":null}}""";
        var (c2, _) = TestCtx.For(Acct, new ApiKeyCredential("k"), new FakeHttp().On(Api + "/key", 200, noLimit), Now);
        Assert.Null((await new OpenRouterProvider().ReadAsync(c2, default)).Line("Key Limit"));
    }

    [Theory]
    [InlineData("""{"data":{"usage_daily":1.5,"usage_weekly":4,"usage_monthly":12}}""")]
    [InlineData("""{"data":{"is_management_key":false,"usage_daily":1.5,"usage_weekly":4}}""")]
    [InlineData("""{"data":{"is_management_key":false,"usage_daily":1,"usage_weekly":4,"usage_monthly":12,"limit":10,"limit_remaining":null}}""")]
    [InlineData("""{"error":{"code":500}}""")]
    public async Task KeyResponseMissingWhatTheCardNeedsIsInvalid(string body)
    {
        var (ctx, _) = TestCtx.For(Acct, new ApiKeyCredential("k"), new FakeHttp().On(Api + "/key", 200, body), Now);
        var e = await Assert.ThrowsAsync<ProviderException>(() => new OpenRouterProvider().ReadAsync(ctx, default));
        Assert.Equal(ProviderErrorKind.InvalidResponse, e.Kind);
    }

    [Fact]
    public async Task RejectedKeyAndRateLimitAreClassified()
    {
        var (c1, _) = TestCtx.For(Acct, new ApiKeyCredential("bad"), new FakeHttp().On(Api + "/key", 401, "{}"), Now);
        var e1 = await Assert.ThrowsAsync<ProviderException>(() => new OpenRouterProvider().ReadAsync(c1, default));
        Assert.Equal(ProviderErrorKind.KeyRejected, e1.Kind);

        var limited = new FakeHttp().On(Api + "/key", 429, "", new Dictionary<string, string> { ["retry-after"] = "45" });
        var (c2, _) = TestCtx.For(Acct, new ApiKeyCredential("k"), limited, Now);
        var e2 = await Assert.ThrowsAsync<ProviderException>(() => new OpenRouterProvider().ReadAsync(c2, default));
        Assert.Equal((ProviderErrorKind.RateLimited, TimeSpan.FromSeconds(45)), (e2.Kind, e2.RetryAfter));
    }

    [Fact]
    public async Task UnreadableActivityLeavesYesterdayOutWithoutFailingTheCard()
    {
        var broken = new FakeHttp()
            .On(Api + "/key", 200, ManagementKey).On(Api + "/credits", 200, """{"data":{"total_credits":10,"total_usage":12.5}}""")
            .On(Api + "/keys", 200, KeysPage(1, 0.25, 0.5, 1)).On(Api + "/activity", 500, "");
        var (ctx, _) = TestCtx.For(Acct, new ApiKeyCredential("k"), broken, Now);
        var snap = await new OpenRouterProvider().ReadAsync(ctx, default);
        Assert.Equal(0, Dollars(snap, "Balance"));
        Assert.Null(snap.Line("Yesterday"));
        Assert.Equal(0.25, Dollars(snap, "Today"));
    }

    [Fact]
    public async Task LoginNamesTheAccountAfterTheProvider()
    {
        var ui = new FakeLoginUi();
        ui.Answers.Enqueue("sk-or-v1-abc");
        var result = await new OpenRouterLogin(Management()).LoginAsync(ui, default);
        Assert.Equal("OpenRouter Account", result.Label);
        Assert.Equal(new ApiKeyCredential("sk-or-v1-abc"), result.Credential);

        var ui2 = new FakeLoginUi();
        ui2.Answers.Enqueue("bad");
        var e = await Assert.ThrowsAsync<ProviderException>(() =>
            new OpenRouterLogin(new FakeHttp().On(Api + "/key", 401, "{}")).LoginAsync(ui2, default));
        Assert.Equal(ProviderErrorKind.Unavailable, e.Kind);
    }
}

