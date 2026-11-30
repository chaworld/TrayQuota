using System.Text;
using System.Text.Json.Nodes;
using OpenUsage.Core.Models;
using OpenUsage.Core.Net;
using OpenUsage.Core.Providers;
using OpenUsage.Core.Providers.Cursor;

namespace OpenUsage.Core.Tests.Providers;

public class CursorProviderTests
{
    private static readonly Account Acct = TestCtx.AccountOf(ProviderKind.Cursor, "Cursor");
    private static readonly CursorProvider Provider = new();

    /// A JWT whose subject carries the user id the cursor.com cookie endpoints need.
    private static string Jwt(string user, DateTimeOffset? exp = null)
    {
        var payload = exp == null
            ? $$"""{"sub":"auth0|user_{{user}}"}"""
            : $$"""{"sub":"auth0|user_{{user}}","exp":{{exp.Value.ToUnixTimeSeconds()}},"type":"session"}""";
        return "e30." + PkcePair.Base64Url(Encoding.UTF8.GetBytes(payload)) + ".sig";
    }

    private static readonly string Token = Jwt("fake");

    private const string IndividualUsage = """
        {"autoBucketModels":["fake-model"],"billingCycleEnd":"1764547200000","billingCycleStart":"1761955200000","enabled":true,
         "planUsage":{"apiPercentUsed":40,"autoPercentUsed":20,"limit":40000,"remaining":30000,"totalPercentUsed":25},
         "spendLimitUsage":{"individualLimit":50000,"individualRemaining":38000,"limitType":"user"}}
        """;
    private const string Stripe = """{"customerBalance":-2500,"membershipType":"ultra","subscriptionStatus":"active"}""";
    private const string CreditGrants = """{"hasCreditGrants":true,"totalCents":10000,"usedCents":4000}""";
    private const string GrokBot = """
        {"currentPeriodStart":"2026-10-20T00:00:00Z","hasAvailableUsage":true,"hasNonZeroIncludedLimit":true,
         "nextResetTimestampUtc":"2026-10-27T00:00:00Z","usagePercent":30}
        """;
    private const string NoEvents = """{"totalUsageEventsCount":0}""";

    private static FakeHttp Individual(string plan = "Ultra") => new FakeHttp()
        .On(CursorUsageClient.UsageUrl, 200, IndividualUsage)
        .On(CursorUsageClient.PlanUrl, 200, $$$"""{"planInfo":{"planName":"{{{plan}}}"}}""")
        .On(CursorUsageClient.CreditsUrl, 200, CreditGrants)
        .On(CursorUsageClient.StripeUrl, 200, Stripe)
        .On(CursorUsageClient.GrokBotUsageUrl, 200, GrokBot)
        .On(CursorUsageClient.UsageSummaryUrl, 404, "{}")
        .On(CursorUsageClient.UsageEventsUrl, 200, NoEvents);

    private static ProviderContext Ctx(IHttp http, AccountCredential? cred = null, DateTimeOffset? now = null,
        ProviderState? state = null, bool forced = false) =>
        TestCtx.For(Acct, cred ?? TestCtx.OAuth(Token, "refresh", TestCtx.Now.AddDays(30)), http, now, forced, state).Ctx;

    private static ValuesLine Values(ProviderSnapshot s, string label) => TestCtx.Line<ValuesLine>(s, label);

    [Fact]
    public async Task IndividualSeat_MapsPoolsExtraUsageGrokBotAndCredits()
    {
        var snap = await Provider.ReadAsync(Ctx(Individual()), default);

        Assert.Equal("Ultra", snap.Plan);
        Assert.Equal(25, TestCtx.Line<ProgressLine>(snap, "Total usage").Used);
        Assert.Equal(20, TestCtx.Line<ProgressLine>(snap, "Cursor Models").Used);
        Assert.Equal(40, TestCtx.Line<ProgressLine>(snap, "Other Models").Used);
        var onDemand = TestCtx.Line<ProgressLine>(snap, "On-demand");
        Assert.Equal((120, 500, FormatKind.Dollars), (onDemand.Used, onDemand.Limit, onDemand.Format.Kind));
        Assert.Equal(TestCtx.Line<ProgressLine>(snap, "Total usage").ResetsAt, onDemand.ResetsAt);
        var grok = TestCtx.Line<ProgressLine>(snap, "Grok Bot usage");
        Assert.Equal(30, grok.Used);
        Assert.Equal(new DateTimeOffset(2026, 10, 27, 0, 0, 0, TimeSpan.Zero), grok.ResetsAt);
        Assert.Equal(85, Values(snap, "Credits").Values[0].Number);
        // No usage events: every day reads as zero, so the three history rows show $0 and no tokens.
        Assert.All(new[] { "Today", "Yesterday", "Last 30 Days" }, l => Assert.Equal(0, Values(snap, l).Values[0].Number));
    }

    [Fact]
    public void Descriptors_AreInDeclarationOrderWithTimeRanges()
    {
        var d = Provider.Descriptors(Acct);
        Assert.Equal(["usage", "auto", "api", "onDemand", "grokBot", "requests", "credits", "today", "yesterday", "last30"], d.Select(x => x.Key));
        Assert.Equal("Extra Usage", d.Single(x => x.Key == "onDemand").Title);
        Assert.Equal("On-demand", d.Single(x => x.Key == "onDemand").Label);
        Assert.Equal(ResourceSource.ProgressOrValue, d.Single(x => x.Key == "onDemand").Resources![0].Source);
        Assert.Equal([false, false, false, false, false, false, false, true, true, true], d.Select(x => x.IsTimeRange));
    }

    [Fact]
    public async Task RequestBasedEnterpriseSeat_ShowsRequestsAndOnDemandFromTheRestEndpoints()
    {
        foreach (var planName in new[] { "Enterprise", "Pro" })
        {
            var http = new FakeHttp()
                .On(CursorUsageClient.UsageUrl, 200, """{"billingCycleEnd":"1764547200000","billingCycleStart":"1761955200000","enabled":true,"planUsage":{}}""")
                .On(CursorUsageClient.PlanUrl, 200, $$$"""{"planInfo":{"planName":"{{{planName}}}"}}""")
                .On(CursorUsageClient.UsageSummaryUrl, 200, """
                    {"billingCycleStart":"2026-10-01T00:00:00Z","billingCycleEnd":"2026-11-01T00:00:00Z","membershipType":"enterprise",
                     "individualUsage":{"onDemand":{"enabled":true,"used":2500,"limit":10000}}}
                    """)
                .On(CursorUsageClient.RestUsageUrl, 200, """{"gpt-4":{"numRequests":120,"maxRequestUsage":500},"startOfMonth":"2026-10-01T00:00:00Z"}""")
                .On(CursorUsageClient.GrokBotUsageUrl, 404, "{}")
                .On(CursorUsageClient.UsageEventsUrl, 200, NoEvents);

            var snap = await Provider.ReadAsync(Ctx(http), default);

            Assert.Equal("Enterprise", snap.Plan);
            var requests = TestCtx.Line<ProgressLine>(snap, "Requests");
            Assert.Equal((120, 500, FormatKind.Count), (requests.Used, requests.Limit, requests.Format.Kind));
            Assert.Equal(120, TestCtx.Line<ProgressLine>(snap, "Total usage").Used);
            var onDemand = TestCtx.Line<ProgressLine>(snap, "On-demand");
            Assert.Equal((25, 100), (onDemand.Used, onDemand.Limit));
        }
    }

    [Fact]
    public async Task UnifiedAccount_ReadsCreditBalanceAndAdditionalUsageAndSkipsTheOldEndpoints()
    {
        var http = new FakeHttp()
            .On(CursorUsageClient.UsageUrl, 200, """
                {"billingCycleEnd":"1795333076119","billingCycleStart":"1794728276119","enabled":true,
                 "planUsage":{"autoPercentUsed":0.1083130246412131,"totalPercentUsed":0.1083130246412131},"spendLimitUsage":{"limitType":"user"}}
                """)
            .On(CursorUsageClient.PlanUrl, 200, """{"isMerged":true,"planInfo":{"planName":"Ultra"}}""")
            .On(CursorUsageClient.UsageSummaryUrl, 200, """{"membershipType":"unified_ultra"}""")
            .On(CursorUsageClient.ComplatCreditBalanceUrl, 200, """{"usdRemainingCents":"581149"}""")
            .On(CursorUsageClient.UsageStatusUrl, 200, """
                {"availability":"available","monthlyUsage":{"additionalUsageOff":false,"limitCents":10000,"usedCents":2500,
                 "periodStart":"2026-11-01T00:00:00.000Z","resetsAt":"2026-12-01T00:00:00.000Z"}}
                """)
            .On(CursorUsageClient.UsageEventsUrl, 200, NoEvents);

        var snap = await Provider.ReadAsync(Ctx(http), default);

        Assert.Equal(0.1083, TestCtx.Line<ProgressLine>(snap, "Total usage").Used, 4);
        Assert.Equal(5811.49, Values(snap, "Credits").Values[0].Number);
        var onDemand = TestCtx.Line<ProgressLine>(snap, "On-demand");
        Assert.Equal((25, 100), (onDemand.Used, onDemand.Limit));
        Assert.Equal(new DateTimeOffset(2026, 12, 1, 0, 0, 0, TimeSpan.Zero), onDemand.ResetsAt);
        Assert.DoesNotContain(snap.Lines, l => l.Label is "Cursor Models" or "Grok Bot usage");
        Assert.DoesNotContain(http.Requests, r => r.Url.ToString().StartsWith(CursorUsageClient.StripeUrl) || r.Url.ToString().StartsWith(CursorUsageClient.CreditsUrl));
    }

    [Fact]
    public void TeamPool_PrefersStructuredPercentOverLegacyDollars()
    {
        var usage = JsonNode.Parse("""
            {"enabled":true,"planUsage":{"totalSpend":1022,"remaining":978,"limit":2000,"autoPercentUsed":2.6,"apiPercentUsed":11.65,"totalPercentUsed":4.088},
             "billingCycleStart":1770000000000,"billingCycleEnd":1772592000000,"spendLimitUsage":{"limitType":"team","pooledUsed":0}}
            """)!.AsObject();

        var mapped = CursorUsageMapper.MapUsage(usage, "Team", null, 0);

        var total = Assert.IsType<ProgressLine>(mapped.Lines.Single(l => l.Label == "Total usage"));
        Assert.Equal((4.088, 100, FormatKind.Percent), (total.Used, total.Limit, total.Format.Kind));
        Assert.Equal(2.6, ((ProgressLine)mapped.Lines.Single(l => l.Label == "Cursor Models")).Used);
        Assert.Equal(1_772_592_000_000, total.ResetsAt!.Value.ToUnixTimeMilliseconds());
        Assert.Equal(1_772_592_000_000 - 1_770_000_000_000, total.PeriodDurationMs);
    }

    [Fact]
    public void TeamPool_OnDemandUsesThePoolBudgetAndIsTitledTeamSpend()
    {
        var usage = JsonNode.Parse("""
            {"enabled":true,"planUsage":{"totalPercentUsed":10},
             "spendLimitUsage":{"pooledLimit":50000,"pooledUsed":12000,"pooledRemaining":38000,"individualUsed":3400,"limitType":"team"}}
            """)!.AsObject();

        var mapped = CursorUsageMapper.MapUsage(usage, "Team", null, 0);

        var onDemand = (ProgressLine)mapped.Lines.Single(l => l.Label == "On-demand");
        Assert.Equal((120, 500), (onDemand.Used, onDemand.Limit));
        Assert.Equal("Team Spend", mapped.LineTitles!["On-demand"]);
    }

    [Fact]
    public void ZeroValuesAndMissingFields_AreHandled()
    {
        // No plan usage limit at all is unavailable, never a made-up total.
        var noLimit = JsonNode.Parse("""{"enabled":true,"planUsage":{}}""")!.AsObject();
        var e = Assert.Throws<ProviderException>(() => CursorUsageMapper.MapUsage(noLimit, "Pro", null, 0));
        Assert.Equal(ProviderErrorKind.Unavailable, e.Kind);
        // A billing cycle too long for a long falls back to a month; zero pools still show.
        var odd = JsonNode.Parse("""{"enabled":true,"planUsage":{"autoPercentUsed":0,"apiPercentUsed":0},"billingCycleStart":0,"billingCycleEnd":1e300}""")!.AsObject();
        var mapped = CursorUsageMapper.MapUsage(odd, null, null, 0);
        Assert.Equal(CursorUsageMapper.BillingPeriodMs, ((ProgressLine)mapped.Lines.Single(l => l.Label == "Cursor Models")).PeriodDurationMs);
        Assert.Equal(0, ((ProgressLine)mapped.Lines.Single(l => l.Label == "Other Models")).Used);
        // Only a missing or "Pro" plan name gives way to an org membership.
        Assert.Equal("Ultra", CursorUsageMapper.ResolvedPlanLabel("Ultra", "team"));
        Assert.Equal("Enterprise", CursorUsageMapper.ResolvedPlanLabel(" pro plan ", "enterprise"));
    }

    private const string EventsMixed = """
        {"totalUsageEventsCount":7,"usageEventsDisplay":[
         {"timestamp":"1793000000000","model":"a","kind":"USAGE_EVENT_KIND_USAGE_BASED","isChargeable":true,"chargedCents":124.73,
          "tokenUsage":{"inputTokens":3,"outputTokens":20525,"cacheWriteTokens":112151,"totalCents":121.41}},
         {"timestamp":"1793000001000","model":"b","kind":"USAGE_EVENT_KIND_INCLUDED_IN_PRO","isChargeable":false,"chargedCents":40,
          "tokenUsage":{"inputTokens":3438,"outputTokens":76}},
         {"timestamp":"1793000002000","model":"c","kind":"USAGE_EVENT_KIND_USAGE_BASED","isChargeable":false,"chargedCents":50},
         {"timestamp":"1793000003000","model":"c","kind":"USAGE_EVENT_KIND_ERRORED_NOT_CHARGED"},
         {"timestamp":"1793000003500","model":"b","kind":"USAGE_EVENT_KIND_FREE_CREDIT","isChargeable":false,"chargedCents":40},
         {"timestamp":1793000004000,"model":"b","kind":"USAGE_EVENT_KIND_USAGE_BASED","chargedCents":"3.5"},
         {"timestamp":"1793000005000","model":"b","kind":"USAGE_EVENT_KIND_USAGE_BASED","isChargeable":true}]}
        """;

    private static HttpResult Ok(string body) => new(200, new Dictionary<string, string>(), Encoding.UTF8.GetBytes(body));

    [Fact]
    public void UsageEvents_OnlyOnDemandEventsCountSpend_AndTokensCountEveryKind()
    {
        var page = CursorUsageEvents.ParsePage(Ok(EventsMixed))!;

        Assert.Equal(7, page.TotalCount);
        Assert.Equal([1.2473, 0, 0, 0, 0, 0.035, 0], page.Events.Select(e => e.Totals.Spend));
        Assert.Equal([132_679, 3_514, 0, 0, 0, 0, 0], page.Events.Select(e => e.Totals.Tokens));
        Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(1_793_000_000), page.Events[0].Date);
        Assert.Equal(new CursorTotals(0, 0, 0), CursorUsageEvents.Day([]));
        // An empty page leaves out its list but not its count; anything off-shape is rejected whole.
        Assert.Empty(CursorUsageEvents.ParsePage(Ok("""{"totalUsageEventsCount":0}"""))!.Events);
        foreach (var bad in new[]
                 {
                     """{"error":"unauthorized"}""",
                     """{"usageEventsDisplay":[]}""",
                     """{"totalUsageEventsCount":1,"usageEventsDisplay":[{"kind":"USAGE_EVENT_KIND_USAGE_BASED","chargedCents":5}]}""",
                     """{"totalUsageEventsCount":1,"usageEventsDisplay":[{"timestamp":"1","kind":"USAGE_EVENT_KIND_USAGE_BASED","chargedCents":-5}]}""",
                     """{"totalUsageEventsCount":1,"usageEventsDisplay":[{"timestamp":"1","tokenUsage":{"inputTokens":-1}}]}""",
                     """{"totalUsageEventsCount":1,"usageEventsDisplay":[{"timestamp":"1","tokenUsage":"lots"}]}""",
                 })
            Assert.Null(CursorUsageEvents.ParsePage(Ok(bad)));
    }

    /// Every day holds one on-demand event Cursor charged $1.25 for and one included event worth $9.99 of plan
    /// usage, so only the charge counts.
    private static Func<HttpRequestSpec, HttpResult> DayEvents(Func<int>? status = null, string? retryAfter = null) => req =>
    {
        if (status?.Invoke() is { } code and not 200)
            return new HttpResult(code, retryAfter == null ? new Dictionary<string, string>() : new() { ["retry-after"] = retryAfter }, []);
        var body = JsonNode.Parse(req.Body!)!.AsObject();
        var start = long.Parse((string)body["startDate"]!);
        var end = long.Parse((string)body["endDate"]!);
        var ts = Math.Min(start + 3_600_000, end);
        return Ok($$$"""
            {"totalUsageEventsCount":2,"usageEventsDisplay":[
             {"timestamp":"{{{ts}}}","model":"claude","kind":"USAGE_EVENT_KIND_USAGE_BASED","isChargeable":true,"chargedCents":125,"tokenUsage":{"inputTokens":3,"outputTokens":200}},
             {"timestamp":"{{{ts}}}","model":"composer","kind":"USAGE_EVENT_KIND_INCLUDED_IN_PRO","isChargeable":false,"chargedCents":999,"tokenUsage":{"inputTokens":3000,"outputTokens":100}}]}
            """);
    };

    private static FakeHttp HistoryHttp(Func<HttpRequestSpec, HttpResult> events, bool withUsage = true) => (withUsage
            ? new FakeHttp().On(CursorUsageClient.UsageUrl, 200, IndividualUsage)
            : new FakeHttp())
        .On(CursorUsageClient.PlanUrl, 200, """{"planInfo":{"planName":"Ultra"}}""")
        .On(CursorUsageClient.CreditsUrl, 200, "{}")
        .On(CursorUsageClient.StripeUrl, 200, "{}")
        .On(CursorUsageClient.GrokBotUsageUrl, 404, "{}")
        .On(CursorUsageClient.UsageSummaryUrl, 404, "{}")
        .On(CursorUsageClient.UsageEventsUrl, events);

    private static int EventRequests(FakeHttp http) => http.Requests.Count(r => r.Url.ToString().StartsWith(CursorUsageClient.UsageEventsUrl));

    [Fact]
    public async Task History_RowsShowWhatCursorChargedAndTheTokens_AndLaterRefreshRereadsOnlyTodayAndYesterday()
    {
        var http = HistoryHttp(DayEvents());
        var state = new ProviderState();

        var snap = await Provider.ReadAsync(Ctx(http, state: state), default);

        var today = Values(snap, "Today").Values;
        Assert.Equal((1.25, MetricKind.Dollars), (today[0].Number, today[0].Kind));
        Assert.Equal((3303, MetricKind.Count, "tokens"), (today[1].Number, today[1].Kind, today[1].Label));
        Assert.Equal(1.25, Values(snap, "Yesterday").Values[0].Number);
        Assert.Equal(37.5, Values(snap, "Last 30 Days").Values[0].Number);
        Assert.Equal(30, EventRequests(http));
        var first = http.Requests.First(r => r.Url.ToString().StartsWith(CursorUsageClient.UsageEventsUrl));
        Assert.Equal("POST", first.Method);
        Assert.Equal($"WorkosCursorSessionToken=user_fake%3A%3A{Token}", first.Headers!["Cookie"]);
        Assert.Equal("https://cursor.com", first.Headers["Origin"]);

        var before = EventRequests(http);
        var again = await Provider.ReadAsync(Ctx(http, state: state, forced: true), default);
        Assert.Equal(2, EventRequests(http) - before);
        Assert.Equal(37.5, Values(again, "Last 30 Days").Values[0].Number);
    }

    [Fact]
    public async Task History_A429StopsTheSweepAndWaitsForRetryAfterOrAnHour()
    {
        foreach (var (retryAfter, wait) in new[] { ("120", 120.0), ((string?)null, 3600.0) })
        {
            var failing = true;
            var http = HistoryHttp(DayEvents(() => failing ? 429 : 200, retryAfter));
            var state = new ProviderState();
            var t0 = TestCtx.Now;

            var first = await Provider.ReadAsync(Ctx(http, state: state, now: t0), default);
            var firstSweep = EventRequests(http);
            Assert.InRange(firstSweep, 1, 4);
            // No day was read, so there is no row rather than a made-up zero.
            Assert.DoesNotContain(first.Lines, l => l.Label is "Today" or "Yesterday" or "Last 30 Days");

            failing = false;
            await Provider.ReadAsync(Ctx(http, state: state, now: t0.AddSeconds(wait - 1)), default);
            Assert.Equal(firstSweep, EventRequests(http));

            var later = await Provider.ReadAsync(Ctx(http, state: state, now: t0.AddSeconds(wait + 1)), default);
            Assert.Equal(30, EventRequests(http) - firstSweep);
            Assert.Equal(37.5, Values(later, "Last 30 Days").Values[0].Number);
        }
    }

    private static string RefreshedBody(string token) => $$"""{"access_token":"{{token}}","id_token":"fake","shouldLogout":false}""";

    private static readonly DateTimeOffset Expiry = TestCtx.Now.AddDays(1);
    private static readonly string OldToken = Jwt("old", Expiry);
    private static readonly string NewToken = Jwt("new", Expiry.AddDays(60));

    [Fact]
    public async Task TokenInItsLastWeek_IsRefreshedFirstAndSaved()
    {
        var http = HistoryHttp(DayEvents()).On(CursorUsageClient.RefreshUrl, 200, RefreshedBody(NewToken));
        var cred = new OAuthCredential(new OAuthTokens(OldToken, OldToken, Expiry));
        var (ctx, creds) = TestCtx.For(Acct, cred, http);

        await Provider.ReadAsync(ctx, default);

        var refresh = http.Requests.Single(r => r.Url.ToString() == CursorUsageClient.RefreshUrl);
        var body = JsonNode.Parse(refresh.Body!)!.AsObject();
        Assert.Equal("refresh_token", (string)body["grant_type"]!);
        Assert.Equal(CursorUsageClient.ClientId, (string)body["client_id"]!);
        Assert.Equal(OldToken, (string)body["refresh_token"]!);
        var usageAuth = http.Requests.First(r => r.Url.ToString() == CursorUsageClient.UsageUrl).Headers!["Authorization"];
        Assert.Equal("Bearer " + NewToken, usageAuth);
        var saved = ((OAuthCredential)creds.Credential!).Tokens;
        Assert.Equal((NewToken, NewToken, Expiry.AddDays(60)), (saved.AccessToken, saved.RefreshToken, saved.ExpiresAt));
    }

    [Fact]
    public async Task RejectedToken_IsRefreshedOnceAndRetried()
    {
        var http = HistoryHttp(DayEvents(), withUsage: false)
            .On(CursorUsageClient.UsageUrl, 401, "{}")
            .On(CursorUsageClient.UsageUrl, 200, IndividualUsage)
            .On(CursorUsageClient.RefreshUrl, 200, RefreshedBody(NewToken));
        // Far from expiry, so only the 401 triggers the renewal.
        var cred = new OAuthCredential(new OAuthTokens(OldToken, OldToken, TestCtx.Now.AddDays(30)));

        await Provider.ReadAsync(TestCtx.For(Acct, cred, http).Ctx, default);

        var usageTokens = http.Requests.Where(r => r.Url.ToString() == CursorUsageClient.UsageUrl)
            .Select(r => r.Headers!["Authorization"]).ToList();
        Assert.Equal(["Bearer " + OldToken, "Bearer " + NewToken], usageTokens);
        Assert.Single(http.Requests, r => r.Url.ToString() == CursorUsageClient.RefreshUrl);
    }

    [Fact]
    public async Task CredentialWithoutExpiry_GetsOneFromItsJwt_WithoutRefreshing()
    {
        var http = HistoryHttp(DayEvents());
        var cred = new OAuthCredential(new OAuthTokens(OldToken, OldToken));
        var (ctx, creds) = TestCtx.For(Acct, cred, http, now: Expiry.AddDays(-30));

        await Provider.ReadAsync(ctx, default);

        Assert.Equal(Expiry, ((OAuthCredential)creds.Credential!).Tokens.ExpiresAt);
        Assert.DoesNotContain(http.Requests, r => r.Url.ToString() == CursorUsageClient.RefreshUrl);
    }

    [Fact]
    public async Task FailedRefreshOfExpiredToken_IsSignInExpired()
    {
        var http = HistoryHttp(DayEvents()).On(CursorUsageClient.RefreshUrl, 200, """{"access_token":"","id_token":"","shouldLogout":true}""");
        var cred = new OAuthCredential(new OAuthTokens(OldToken, OldToken));
        var (ctx, creds) = TestCtx.For(Acct, cred, http, now: Expiry.AddHours(1));

        var e = await Assert.ThrowsAsync<ProviderException>(() => Provider.ReadAsync(ctx, default));

        Assert.Equal(ProviderErrorKind.SignInExpired, e.Kind);
        Assert.Equal("Cursor sign-in expired. Sign in again to keep reading usage.", e.Message);
        Assert.Equal(OldToken, ((OAuthCredential)creds.Credential!).Tokens.AccessToken);
    }

    [Fact]
    public async Task FailedEarlyRefresh_KeepsTheStillValidToken()
    {
        var http = HistoryHttp(DayEvents()).On(CursorUsageClient.RefreshUrl, 503, "{}");
        var cred = new OAuthCredential(new OAuthTokens(OldToken, OldToken, Expiry));
        var state = new ProviderState();

        await Provider.ReadAsync(TestCtx.For(Acct, cred, http, state: state).Ctx, default);

        Assert.Single(http.Requests, r => r.Url.ToString() == CursorUsageClient.RefreshUrl);
        Assert.Equal("Bearer " + OldToken, http.Requests.First(r => r.Url.ToString() == CursorUsageClient.UsageUrl).Headers!["Authorization"]);
    }

    [Fact]
    public async Task UsageRateLimit_IsRateLimitedWithRetryAfter()
    {
        var http = new FakeHttp().On(CursorUsageClient.UsageUrl, 429, "{}", new Dictionary<string, string> { ["retry-after"] = "90" });

        var e = await Assert.ThrowsAsync<ProviderException>(() => Provider.ReadAsync(Ctx(http, TestCtx.OAuth(Token, "r", TestCtx.Now.AddDays(30))), default));

        Assert.Equal(ProviderErrorKind.RateLimited, e.Kind);
        Assert.Equal(TimeSpan.FromSeconds(90), e.RetryAfter);
    }

    [Fact]
    public async Task Login_PollsUntilTheBrowserStepIsDone_NamesTheAccountAndSavesExpiry()
    {
        BrowserLauncher.Open = _ => { };
        var token = Jwt("fake", TestCtx.Now.AddDays(60));
        var http = new FakeHttp()
            .On("https://api2.cursor.sh/auth/poll", 404, "{}")
            .On("https://api2.cursor.sh/auth/poll", 200, $$"""{"accessToken":"{{token}}","refreshToken":"{{token}}"}""")
            .On(CursorUsageClient.ProfileUrl, 200, """{"email":"rob@example.com","name":"Rob"}""");
        var ui = new FakeLoginUi();

        var result = await new CursorLogin(http).LoginAsync(ui, default);

        Assert.Equal("rob@example.com", result.Label);
        var tokens = ((OAuthCredential)result.Credential).Tokens;
        Assert.Equal(TestCtx.Now.AddDays(60).ToUnixTimeSeconds(), tokens.ExpiresAt!.Value.ToUnixTimeSeconds());
        Assert.Equal("cursor:user_fake", tokens.Extra(OAuthTokens.IdentityKey));
        Assert.StartsWith("https://cursor.com/loginDeepControl?", ui.BrowserUrls.Single().ToString());
        Assert.Contains("mode=login", ui.BrowserUrls[0].Query);
        Assert.StartsWith("WorkosCursorSessionToken=user_fake%3A%3A", http.Requests.Last().Headers!["Cookie"]);
    }
}
