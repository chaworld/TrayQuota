using OpenUsage.Core.Models;
using OpenUsage.Core.Net;
using OpenUsage.Core.Providers;
using OpenUsage.Core.Providers.OpenCode;
using Xunit;

namespace OpenUsage.Core.Tests;

public class OpenCodeProviderTests
{
    private const string UsageUrl = "https://opencode.ai/zen/go/v1/usage";
    private const string StatusUrl = "https://opencode.ai/console/api/go/status";
    private const string TokenUrl = "https://opencode.ai/console/auth/device/token";
    private static readonly Account Acct = TestCtx.AccountOf(ProviderKind.OpenCode, "OpenCode");

    private const string Usage = """{"usage":{"rolling":{"percent":12,"resetsAt":"2026-07-13T05:30:00Z"},"weekly":{"percent":8,"resetsAt":"2026-07-14T00:00:00Z"},"monthly":{"percent":40,"resetsAt":"2026-08-04T11:18:32Z"}}}""";

    private static AccountCredential SignIn(string? refresh = "refresh") =>
        TestCtx.OAuth("console", refresh, TestCtx.Now.AddDays(1), extras: new() { [OpenCodeLogin.OrgKey] = "wrk_01" });

    [Fact]
    public async Task ApiKeyAccountShowsUsageAndNoPlan()
    {
        var http = new FakeHttp().On(UsageUrl, 200, Usage);
        var (ctx, _) = TestCtx.For(Acct, new ApiKeyCredential("key"), http);

        var snap = await new OpenCodeProvider().ReadAsync(ctx, default);

        Assert.Null(snap.Plan);
        Assert.Equal(["Session", "Weekly", "Monthly"], snap.Lines.Select(l => l.Label).ToArray());
        var session = TestCtx.Line<ProgressLine>(snap, "Session");
        Assert.Equal(12, session.Used);
        Assert.Equal(new DateTimeOffset(2026, 7, 13, 5, 30, 0, TimeSpan.Zero), session.ResetsAt);
        Assert.Equal(5L * 3600 * 1000, session.PeriodDurationMs);
        Assert.Equal(30L * 24 * 3600 * 1000, TestCtx.Line<ProgressLine>(snap, "Monthly").PeriodDurationMs);
        var req = Assert.Single(http.Requests);
        Assert.Equal("Bearer key", req.Headers!["Authorization"]);
        Assert.False(req.Headers.ContainsKey("x-opencode-org-id"));
        Assert.Equal(["session", "weekly", "monthly"], new OpenCodeProvider().Descriptors(Acct).Select(d => d.Key).ToArray());
    }

    [Fact]
    public async Task SignedInAccountShowsPlanAndSendsWorkspaceHeaders()
    {
        var http = new FakeHttp().On(UsageUrl, 200, Usage).On(StatusUrl, 200, """{"product":"go-plus","access":{}}""");
        var (ctx, _) = TestCtx.For(Acct, SignIn(), http);

        var snap = await new OpenCodeProvider().ReadAsync(ctx, default);

        Assert.Equal("Go Plus", snap.Plan);
        Assert.Equal("wrk_01", http.Requests.Single(r => r.Url.ToString() == UsageUrl).Headers!["x-opencode-org-id"]);
        Assert.Equal("wrk_01", http.Requests.Single(r => r.Url.ToString() == StatusUrl).Headers!["x-org-id"]);
    }

    [Fact]
    public async Task FailedHourlyPlanReadKeepsUsageAndDropsThePlan()
    {
        var http = new FakeHttp().On(UsageUrl, 200, Usage).On(StatusUrl, 200, """{"product":"go"}""").On(StatusUrl, 500, "{}");
        var state = new ProviderState();
        var (c1, _) = TestCtx.For(Acct, SignIn(), http, state: state);
        Assert.Equal("Go", (await new OpenCodeProvider().ReadAsync(c1, default)).Plan);

        var (c2, _) = TestCtx.For(Acct, SignIn(), http, TestCtx.Now.AddMinutes(30), state: state);
        Assert.Equal("Go", (await new OpenCodeProvider().ReadAsync(c2, default)).Plan);
        Assert.Single(http.Requests, r => r.Url.ToString() == StatusUrl);

        var (c3, _) = TestCtx.For(Acct, SignIn(), http, TestCtx.Now.AddHours(1), state: state);
        var snap = await new OpenCodeProvider().ReadAsync(c3, default);
        Assert.Null(snap.Plan);
        Assert.Equal(3, snap.Lines.Count);
    }

    [Fact]
    public async Task UntouchedRollingWindowDropsItsPlaceholderReset()
    {
        // Zero usage and a reset exactly one period ahead of the response's Date header: the placeholder.
        var date = TestCtx.Now;
        var placeholder = date.AddHours(5).AddMilliseconds(800).ToString("yyyy-MM-ddTHH:mm:ss.fffZ", System.Globalization.CultureInfo.InvariantCulture);
        var body = "{\"usage\":{\"rolling\":{\"percent\":0,\"resetsAt\":\"" + placeholder +
            "\"},\"weekly\":{\"percent\":1,\"resetsAt\":\"2026-07-16T00:00:00Z\"},\"monthly\":{\"percent\":0,\"resetsAt\":\"2026-08-04T00:00:00Z\"}}}";
        var http = new FakeHttp().On(UsageUrl, 200, body, new Dictionary<string, string> { ["Date"] = date.ToString("R") });
        var (ctx, _) = TestCtx.For(Acct, new ApiKeyCredential("key"), http);

        var snap = await new OpenCodeProvider().ReadAsync(ctx, default);

        Assert.Null(TestCtx.Line<ProgressLine>(snap, "Session").ResetsAt);
        Assert.NotNull(TestCtx.Line<ProgressLine>(snap, "Weekly").ResetsAt);
        Assert.NotNull(TestCtx.Line<ProgressLine>(snap, "Monthly").ResetsAt);
    }

    [Fact]
    public async Task MissingWindowIsInvalidAndEntitlementErrorIsUnavailable()
    {
        var bad = new FakeHttp().On(UsageUrl, 200, """{"usage":{"rolling":{"percent":1,"resetsAt":"2026-07-13T05:30:00Z"}}}""");
        var (c1, _) = TestCtx.For(Acct, new ApiKeyCredential("key"), bad);
        var invalid = await Assert.ThrowsAsync<ProviderException>(() => new OpenCodeProvider().ReadAsync(c1, default));
        Assert.Equal(ProviderErrorKind.InvalidResponse, invalid.Kind);

        var noPlan = new FakeHttp().On(UsageUrl, 403, """{"error":{"type":"EntitlementError"}}""");
        var (c2, _) = TestCtx.For(Acct, SignIn(), noPlan);
        var e = await Assert.ThrowsAsync<ProviderException>(() => new OpenCodeProvider().ReadAsync(c2, default));
        Assert.Equal(ProviderErrorKind.Unavailable, e.Kind);
        Assert.Equal("No OpenCode Go subscription on this account.", e.Message);
    }

    [Fact]
    public async Task UnauthorizedRenewsOnceAndASecondRefusalIsSignInExpired()
    {
        var ok = new FakeHttp().On(UsageUrl, 401, "{}").On(UsageUrl, 200, Usage).On(StatusUrl, 200, """{"product":"go"}""")
            .On(TokenUrl, 200, """{"access_token":"fresh","refresh_token":"r2","expires_in":3600}""");
        var (c1, creds) = TestCtx.For(Acct, SignIn(), ok);
        var snap = await new OpenCodeProvider().ReadAsync(c1, default);
        Assert.Equal("Go", snap.Plan);
        Assert.Equal("fresh", ((OAuthCredential)creds.Credential!).Tokens.AccessToken);
        Assert.Equal("wrk_01", ((OAuthCredential)creds.Credential!).Tokens.Extra(OpenCodeLogin.OrgKey));

        var refused = new FakeHttp().On(UsageUrl, 401, "{}").On(TokenUrl, 401, """{"error":"invalid_grant"}""");
        var (c2, _) = TestCtx.For(Acct, SignIn(), refused);
        var e = await Assert.ThrowsAsync<ProviderException>(() => new OpenCodeProvider().ReadAsync(c2, default));
        Assert.Equal(ProviderErrorKind.SignInExpired, e.Kind);
    }

    [Fact]
    public async Task LoginKeepsTheWorkspaceAndNamesTheAccountByEmail()
    {
        var http = DeviceFlowFake.Start("https://opencode.ai/console/auth/device/code", TokenUrl,
                """{"access_token":"console","refresh_token":"r1","expires_in":3600,"org_id":"wrk_01"}""")
            .On("https://opencode.ai/console/api/user", 200, """{"id":"usr_01","email":"dev@example.com"}""");
        var ui = new FakeLoginUi();

        var result = await new OpenCodeLogin(http).LoginAsync(ui, default);

        Assert.Equal("dev@example.com", result.Label);
        Assert.Equal("opencode:usr_01:wrk_01", result.Credential.Identity);
        Assert.Equal("wrk_01", ((OAuthCredential)result.Credential).Tokens.Extra("org_id"));
        Assert.Contains("supports_org_scope=true", DeviceFlowFake.Form(http.Requests[0]));
        Assert.Equal("wrk_01", http.Requests.Last().Headers!["x-org-id"]);
    }

    [Fact]
    public async Task LoginWithoutAWorkspaceIsAnInvalidResponse()
    {
        var http = DeviceFlowFake.Start("https://opencode.ai/console/auth/device/code", TokenUrl, """{"access_token":"console"}""");
        await Assert.ThrowsAsync<LoginException>(() => new OpenCodeLogin(http).LoginAsync(new FakeLoginUi(), default));
    }
}
