using System.Text.Json;
using OpenUsage.Core.Models;
using OpenUsage.Core.Net;
using OpenUsage.Core.Providers.Muse;
using Xunit;

namespace OpenUsage.Core.Tests;

public class MuseProviderTests
{
    private const string KeyUrl = "https://api.meta.ai/muse-code/key";
    private const string InferenceKey = "LLM|1234|SYNTHETIC-inference-key";
    private static readonly Account Acct = TestCtx.AccountOf(ProviderKind.Muse, "muse@example.com");
    private static readonly DateTimeOffset SessionReset = new(2026, 7, 13, 4, 40, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset WeeklyReset = new(2026, 7, 16, 1, 40, 0, TimeSpan.Zero);

    private static string Body(bool subscribed = true, string? usage = null) =>
        $$"""{"api_key":"{{InferenceKey}}","user_email":"muse@example.com","is_subs_active":{{(subscribed ? "true" : "false")}},"subs_tier_name":"Power Usage"{{(usage == null ? "" : ",\"subs_usage\":" + usage)}}}""";

    private static readonly string Active =
        """{"window":{"used_percent":42,"resets_at":""" + SessionReset.ToUnixTimeSeconds() +
        ""","window_duration_mins":300},"weekly":{"used_percent":18,"resets_at":""" + WeeklyReset.ToUnixTimeSeconds() + "}}";

    private static Task<ProviderSnapshot> Read(string body, DateTimeOffset? now = null, ProviderSnapshot? last = null, int status = 200, FakeHttp? http = null)
    {
        http ??= new FakeHttp();
        http.On(KeyUrl, status, body);
        var (ctx, _) = TestCtx.For(Acct, TestCtx.OAuth("dca:token", refresh: null), http, now, last: last);
        return new MuseProvider().ReadAsync(ctx, default);
    }

    private static ProgressLine P(string label, double used, DateTimeOffset? reset, long periodMs) =>
        new(label, used, 100, ProgressFormat.Percent, reset, periodMs);

    private const long SessionMs = 5L * 3600 * 1000;
    private const long WeekMs = 7L * 24 * 3600 * 1000;

    [Fact]
    public async Task ReadsPlanSessionAndWeeklyWithOnePostedKeyRead()
    {
        var http = new FakeHttp();
        var snap = await Read(Body(usage: Active), http: http);

        Assert.Equal("Power Usage", snap.Plan);
        Assert.Equal<MetricLine>([P("Session", 42, SessionReset, SessionMs), P("Weekly", 18, WeeklyReset, WeekMs)], snap.Lines);
        var req = Assert.Single(http.Requests);
        Assert.Equal("POST", req.Method);
        Assert.Equal("Bearer dca:token", req.Headers!["Authorization"]);
        Assert.Equal("1.0.0", req.Headers["x-api-version"]);
        Assert.Equal("""{"onboard":false}""", System.Text.Encoding.UTF8.GetString(req.Body!));
        Assert.Equal(["session", "weekly"], new MuseProvider().Descriptors(Acct).Select(d => d.Key).ToArray());
    }

    [Fact]
    public async Task AWindowMuseLeavesOutKeepsItsLastKnownValue()
    {
        var reported = await Read(Body(usage: Active));

        var idle = await Read(Body(), last: reported);
        Assert.Equal(reported.Lines, idle.Lines);

        var afterReset = await Read(Body(), SessionReset.AddMinutes(1), reported);
        Assert.Equal<MetricLine>([P("Session", 0, null, SessionMs), P("Weekly", 18, WeeklyReset, WeekMs)], afterReset.Lines);

        var weeklyOnly = await Read(Body(usage: """{"weekly":{"used_percent":20}}"""), last: reported);
        Assert.Equal<MetricLine>([P("Session", 0, null, SessionMs), P("Weekly", 20, null, WeekMs)], weeklyOnly.Lines);
    }

    [Fact]
    public async Task PlanNotUsedYetReadsZeroAndOverTheLimitIsKept()
    {
        var fresh = await Read(Body());
        Assert.Equal<MetricLine>([P("Session", 0, null, SessionMs), P("Weekly", 0, null, WeekMs)], fresh.Lines);

        var over = await Read(Body(usage: """{"weekly":{"used_percent":130.5,"resets_at":1794000000}}"""));
        Assert.Equal(P("Weekly", 130.5, DateTimeOffset.FromUnixTimeSeconds(1794000000), WeekMs), over.Lines.Last());
    }

    [Fact]
    public async Task AccountWithoutSubscriptionIsUnavailable()
    {
        var e = await Assert.ThrowsAsync<ProviderException>(() => Read(Body(subscribed: false)));
        Assert.Equal(ProviderErrorKind.Unavailable, e.Kind);
        Assert.Equal("No Muse Code subscription on this account.", e.Message);
    }

    [Fact]
    public async Task RefusedSignInAndRateLimitAreClassified()
    {
        var signIn = await Assert.ThrowsAsync<ProviderException>(() => Read("""{"error":"unauthorized"}""", status: 401));
        Assert.Equal(ProviderErrorKind.SignInExpired, signIn.Kind);

        var http = new FakeHttp().On(KeyUrl, 429, "", new Dictionary<string, string> { ["retry-after"] = "120" });
        var (ctx, _) = TestCtx.For(Acct, TestCtx.OAuth("dca:token", refresh: null), http);
        var limited = await Assert.ThrowsAsync<ProviderException>(() => new MuseProvider().ReadAsync(ctx, default));
        Assert.Equal(ProviderErrorKind.RateLimited, limited.Kind);
        Assert.Equal(TimeSpan.FromSeconds(120), limited.RetryAfter);
    }

    [Fact]
    public async Task InferenceKeyNeverReachesTheSnapshotOrErrors()
    {
        var snap = await Read(Body(usage: Active));
        Assert.DoesNotContain("SYNTHETIC-inference-key", JsonSerializer.Serialize(snap, Json.Options));

        foreach (var (status, body) in new[] { (200, $$"""{"api_key":"{{InferenceKey}}","is_subs_active":"yes"}"""), (500, Active), (429, Active) })
        {
            var e = await Assert.ThrowsAsync<ProviderException>(() => Read(body, status: status));
            Assert.DoesNotContain("SYNTHETIC-inference-key", e.Message);
        }
    }

    [Fact]
    public async Task LoginUsesDeviceFlowWithoutScopeAndTakesTheReportedEmail()
    {
        var http = DeviceFlowFake.Start("https://auth.meta.com/oidc/device/authorization/", "https://auth.meta.com/oidc/device/token/",
            """{"access_token":"dca:abc"}""").On(KeyUrl, 200, Body(usage: Active));
        var ui = new FakeLoginUi();

        var result = await new MuseLogin(http).LoginAsync(ui, default);

        Assert.Equal("muse@example.com", result.Label);
        var tokens = ((OAuthCredential)result.Credential).Tokens;
        Assert.Equal("dca:abc", tokens.AccessToken);
        Assert.Null(tokens.RefreshToken);
        Assert.Equal("muse:muse@example.com", result.Credential.Identity);
        Assert.Equal("ABCD-1234", ui.DeviceCodes.Single().Code);
        var start = DeviceFlowFake.Form(http.Requests[0]);
        Assert.Contains("client_id=1031625952748946", start);
        Assert.DoesNotContain("scope", start);
    }
}

