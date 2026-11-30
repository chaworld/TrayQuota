using System.Globalization;
using System.Text;
using TrayQuota.Core.Models;
using TrayQuota.Core.Net;
using TrayQuota.Core.Providers;
using TrayQuota.Core.Providers.Ollama;
using Xunit;

namespace TrayQuota.Core.Tests;

public class OllamaProviderTests
{
    private const string Host = "https://ollama.com";
    private static readonly Account Acct = TestCtx.AccountOf(ProviderKind.Ollama, "Ollama");
    private static readonly DateTimeOffset Now = TestCtx.Now;
    private static readonly DateTime UtcToday = Now.UtcDateTime.Date;
    private const string Balance = """{"included":{"balance_usd":72.5,"allowance_usd":100},"purchased":{"balance_usd":3.5}}""";

    /// A day of 4 requests worth $0.25 (3000 input incl. 1000 cached, 300 output), today twice that, a quiet
    /// yesterday and a costly day 30 days back that Last 30 Days leaves out. `legacy` reports requests only.
    private static string Usage(string range, bool legacy = false, bool zeros = false)
    {
        var days = range == "30d" ? 30 : 7;
        var inv = CultureInfo.InvariantCulture;
        var buckets = new List<string>();
        for (var ago = days; ago >= 0; ago--)
        {
            var scale = zeros ? 0 : ago switch { 0 => 2, 1 => 0, 30 => 400, _ => 1 };
            var from = UtcToday.AddDays(-ago);
            var until = ago == 0 ? Now.UtcDateTime : from.AddDays(1);
            var figures = legacy
                ? $"\"request_count\":{4 * scale}"
                : string.Create(inv, $"\"request_count\":{4 * scale},\"usage_usd\":{0.25 * scale},\"input_tokens\":{3000 * scale},\"cached_input_tokens\":{1000 * scale},\"output_tokens\":{300 * scale}");
            var groups = scale == 0 ? "" : """{"model":"glm-5.3-flash","request_count":1},{"model":"gpt-oss:120b","request_count":1}""";
            buckets.Add($"{{\"from\":\"{from:yyyy-MM-ddTHH:mm:ssZ}\",\"until\":\"{until:yyyy-MM-ddTHH:mm:ssZ}\",{figures},\"groups\":[{groups}]}}");
        }
        return $"{{\"range\":\"{range}\",\"granularity\":\"day\",\"group_by\":\"model\",\"buckets\":[{string.Join(",", buckets)}]}}";
    }

    private static FakeHttp Route(string balance = Balance, bool legacy = false) =>
        new FakeHttp()
            .On(Host + "/api/balance", 200, balance)
            .On(Host + "/api/me", 200, """{"Email":"dev@example.com","Plan":"pro"}""")
            .On(Host + "/api/usage", r => new HttpResult(200, new Dictionary<string, string>(),
                Encoding.UTF8.GetBytes(Usage(r.Url.Query.Contains("range=30d") ? "30d" : "7d", legacy))));

    private static List<string> UsageQueries(FakeHttp http) =>
        http.Requests.Where(r => r.Url.AbsolutePath == "/api/usage").Select(r => r.Url.Query).ToList();

    private static ValuesLine V(ProviderSnapshot s, string label) => TestCtx.Line<ValuesLine>(s, label);

    [Fact]
    public async Task MapsLimitsPurchasedCreditsAndPerUtcDayHistory()
    {
        var http = Route();
        var (ctx, _) = TestCtx.For(Acct, new ApiKeyCredential("ollama-key"), http);

        var snap = await new OllamaProvider().ReadAsync(ctx, default);

        Assert.Equal("Pro", snap.Plan);
        var monthly = TestCtx.Line<ProgressLine>(snap, "Monthly");
        Assert.Equal((27.5, 100), (monthly.Used, monthly.Limit));
        Assert.Equal(ProgressFormat.Dollars, monthly.Format);
        Assert.Equal(3.5, V(snap, "Purchased Credits").Values[0].Number);
        var today = V(snap, "Today").Values;
        Assert.Equal([0.5, 6600], today.Select(v => v.Number).ToArray());
        Assert.Equal([MetricKind.Dollars, MetricKind.Count], today.Select(v => v.Kind).ToArray());
        Assert.Equal([0.0, 0.0], V(snap, "Yesterday").Values.Select(v => v.Number).ToArray());
        Assert.Equal([7.5, 99000], V(snap, "Last 30 Days").Values.Select(v => v.Number).ToArray());
        var requests = V(snap, "Requests").Values.Single();
        Assert.Equal((120.0, "in 30 days"), (requests.Number, requests.Label));
        Assert.Equal(["?range=30d&group_by=model"], UsageQueries(http));
        Assert.Equal("Bearer ollama-key", http.Requests[0].Headers!["Authorization"]);
        Assert.Equal(["session", "weekly", "monthly", "purchasedCredits", "today", "yesterday", "last30", "requests"],
            new OllamaProvider().Descriptors(Acct).Select(d => d.Key).ToArray());
        Assert.True(new OllamaProvider().Descriptors(Acct).Single(d => d.Key == "today").IsTimeRange);
    }

    [Fact]
    public async Task TodayAndYesterdayAreReadHourlyFromSevenDaysAndWhenForced()
    {
        var http = Route();
        var state = new ProviderState();
        var (c1, _) = TestCtx.For(Acct, new ApiKeyCredential("k"), http, state: state);
        await new OllamaProvider().ReadAsync(c1, default);

        var (c2, _) = TestCtx.For(Acct, new ApiKeyCredential("k"), http, Now.AddMinutes(5), state: state);
        var again = await new OllamaProvider().ReadAsync(c2, default);
        Assert.Single(UsageQueries(http));
        Assert.Equal(7.5, V(again, "Last 30 Days").Values[0].Number);

        var (c3, _) = TestCtx.For(Acct, new ApiKeyCredential("k"), http, Now.AddMinutes(61), state: state);
        var hourly = await new OllamaProvider().ReadAsync(c3, default);
        Assert.Equal(["?range=30d&group_by=model", "?range=7d&group_by=model"], UsageQueries(http));
        Assert.Equal(7.5, V(hourly, "Last 30 Days").Values[0].Number);

        var (c4, _) = TestCtx.For(Acct, new ApiKeyCredential("k"), http, Now.AddMinutes(62), forced: true, state: state);
        await new OllamaProvider().ReadAsync(c4, default);
        Assert.Equal(3, UsageQueries(http).Count);
    }

    [Fact]
    public async Task LegacyPlanReportsRequestsAloneAndFreePlanReadsZero()
    {
        var (c1, _) = TestCtx.For(Acct, new ApiKeyCredential("k"), Route(legacy: true));
        var legacy = await new OllamaProvider().ReadAsync(c1, default);
        Assert.Null(legacy.Line("Today"));
        Assert.Equal(120, V(legacy, "Requests").Values.Single().Number);

        const string free = """{"included":{"balance_usd":0,"allowance_usd":0},"purchased":{"balance_usd":0}}""";
        var (c2, _) = TestCtx.For(Acct, new ApiKeyCredential("k"), Route(free));
        var snap = await new OllamaProvider().ReadAsync(c2, default);
        Assert.Null(snap.Line("Monthly"));
        Assert.Equal(0, V(snap, "Purchased Credits").Values.Single().Number);
        Assert.Equal(["Purchased Credits", "Today", "Yesterday", "Last 30 Days", "Requests"], snap.Lines.Select(l => l.Label).ToArray());
    }

    [Fact]
    public async Task LegacySessionAndWeeklyUseRemainingPercent()
    {
        const string balance = """{"included":{"session":{"remaining_percent":80,"resets_at":"2026-07-13T05:00:00Z"},"weekly":{"remaining_percent":100.5}}}""";
        var (ctx, _) = TestCtx.For(Acct, new ApiKeyCredential("k"), Route(balance));
        var snap = await new OllamaProvider().ReadAsync(ctx, default);
        var session = TestCtx.Line<ProgressLine>(snap, "Session");
        Assert.Equal(20, session.Used);
        Assert.Equal(5L * 3600 * 1000, session.PeriodDurationMs);
        var weekly = TestCtx.Line<ProgressLine>(snap, "Weekly");
        Assert.Equal(0, weekly.Used);
        Assert.Null(weekly.ResetsAt);
        Assert.Null(weekly.PeriodDurationMs);
    }

    [Theory]
    [InlineData("""{"purchased":{"balance_usd":0}}""")]
    [InlineData("""{"ok":true}""")]
    [InlineData("[]")]
    public async Task BalanceWithoutIncludedIsInvalid(string body)
    {
        var (ctx, _) = TestCtx.For(Acct, new ApiKeyCredential("k"), Route(body));
        var e = await Assert.ThrowsAsync<ProviderException>(() => new OllamaProvider().ReadAsync(ctx, default));
        Assert.Equal(ProviderErrorKind.InvalidResponse, e.Kind);
    }

    [Fact]
    public async Task RejectedKeyAndRateLimitAreClassifiedAndFailedHistoryDoesNotFailTheCard()
    {
        var rejected = new FakeHttp().On(Host + "/api/balance", 401, "{}");
        var (c1, _) = TestCtx.For(Acct, new ApiKeyCredential("bad"), rejected);
        var e1 = await Assert.ThrowsAsync<ProviderException>(() => new OllamaProvider().ReadAsync(c1, default));
        Assert.Equal(ProviderErrorKind.KeyRejected, e1.Kind);

        var limited = new FakeHttp().On(Host + "/api/balance", 429, "", new Dictionary<string, string> { ["retry-after"] = "30" });
        var (c2, _) = TestCtx.For(Acct, new ApiKeyCredential("k"), limited);
        var e2 = await Assert.ThrowsAsync<ProviderException>(() => new OllamaProvider().ReadAsync(c2, default));
        Assert.Equal((ProviderErrorKind.RateLimited, TimeSpan.FromSeconds(30)), (e2.Kind, e2.RetryAfter));

        var noHistory = new FakeHttp().On(Host + "/api/balance", 200, Balance).On(Host + "/api/me", 500, "").On(Host + "/api/usage", 500, "");
        var (c3, _) = TestCtx.For(Acct, new ApiKeyCredential("k"), noHistory);
        var snap = await new OllamaProvider().ReadAsync(c3, default);
        Assert.Null(snap.Plan);
        Assert.Null(snap.Line("Today"));
        Assert.NotNull(snap.Line("Monthly"));
    }

    [Fact]
    public async Task LoginNamesTheAccountAfterTheEmailOrFallsBackToOllama()
    {
        var ui = new FakeLoginUi();
        ui.Answers.Enqueue("  ollama-key  ");
        var result = await new OllamaLogin(Route()).LoginAsync(ui, default);
        Assert.Equal("dev@example.com", result.Label);
        Assert.Equal(new ApiKeyCredential("ollama-key"), result.Credential);

        var noEmail = new FakeHttp().On(Host + "/api/balance", 200, Balance).On(Host + "/api/me", 200, """{"Plan":"free"}""")
            .On(Host + "/api/usage", 200, Usage("30d"));
        var ui2 = new FakeLoginUi();
        ui2.Answers.Enqueue("k2");
        Assert.Equal("Ollama", (await new OllamaLogin(noEmail).LoginAsync(ui2, default)).Label);
    }

    [Fact]
    public async Task LoginShowsARejectedKeyAsUnavailableAndBlankKeyCancels()
    {
        var ui = new FakeLoginUi();
        ui.Answers.Enqueue("bad");
        var e = await Assert.ThrowsAsync<ProviderException>(() =>
            new OllamaLogin(new FakeHttp().On(Host + "/api/balance", 401, "{}")).LoginAsync(ui, default));
        Assert.Equal(ProviderErrorKind.Unavailable, e.Kind);
        Assert.DoesNotContain("Replace it", e.Message);

        await Assert.ThrowsAsync<LoginException>(() => new OllamaLogin(Route()).LoginAsync(new FakeLoginUi(), default));
    }
}
