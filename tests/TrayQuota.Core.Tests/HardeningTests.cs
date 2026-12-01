using System.Net;
using TrayQuota.Core.Engine;
using TrayQuota.Core.Net;
using TrayQuota.Core.Providers;
using TrayQuota.Core.Storage;

namespace TrayQuota.Core.Tests;

/// Limits on what a provider's answer, a pasted setting or a stray local request can make the app do.
public class ServerTimeTests
{
    private static readonly DateTimeOffset Now = TestCtx.Now;

    [Theory]
    [InlineData(double.NaN, 0)]
    [InlineData(-5, 0)]
    [InlineData(3600, 3600)]
    [InlineData(1e300, ServerTime.MaxLifetimeSeconds)]
    public void LifetimesAreClampedToZeroAndFourHundredDays(double seconds, double expected) =>
        Assert.Equal(Now.AddSeconds(expected), ServerTime.After(Now, seconds));

    [Theory]
    [InlineData(0, 1)]
    [InlineData(double.NaN, 1)]
    [InlineData(5, 5)]
    [InlineData(1e12, 60)]
    public void PollIntervalStaysBetweenOneSecondAndOneMinute(double seconds, double expected) =>
        Assert.Equal(TimeSpan.FromSeconds(expected), ServerTime.PollInterval(seconds));

    [Fact]
    public void DeviceLifetimeIsAtMostHalfAnHour() =>
        Assert.Equal(TimeSpan.FromMinutes(30), ServerTime.DeviceLifetime(1e9));

    [Fact]
    public async Task PollerSleepsAtLeastOneSecondAndSlowDownStopsAtOneMinute()
    {
        var sleeps = new List<TimeSpan>();
        var answers = new Queue<DevicePoll<string>>([DevicePoll<string>.Pending(), DevicePoll<string>.Done("ok")]);
        var value = await DeviceCodePoller.PollAsync(TimeSpan.Zero, TimeSpan.FromMinutes(5), () => Task.FromResult(answers.Dequeue()),
            CancellationToken.None, (d, _) => { sleeps.Add(d); return Task.CompletedTask; });
        Assert.Equal("ok", value);
        Assert.Equal([TimeSpan.FromSeconds(1)], sleeps);

        sleeps.Clear();
        answers = new Queue<DevicePoll<string>>([DevicePoll<string>.SlowDown(), DevicePoll<string>.Done("ok")]);
        await DeviceCodePoller.PollAsync(TimeSpan.FromSeconds(58), TimeSpan.FromMinutes(5), () => Task.FromResult(answers.Dequeue()),
            CancellationToken.None, (d, _) => { sleeps.Add(d); return Task.CompletedTask; });
        Assert.Equal([TimeSpan.FromSeconds(60)], sleeps);
    }

    [Fact]
    public void ANegativeRetryAfterFallsBackToTheNormalDelay()
    {
        var b = RefreshBackoff.After(new RefreshFailure("x", FailureKind.RateLimited, TimeSpan.FromSeconds(-30)), null, Now);
        Assert.Equal(Now + RefreshBackoff.Delay(1), b.RetryAt);
    }
}

public class UrlGuardTests
{
    private static readonly Uri Start = new("https://auth.x.ai/oauth2/device/code");

    [Theory]
    [InlineData("https://accounts.x.ai/device", true)]
    [InlineData("https://x.ai/device", true)]
    [InlineData("https://grok.com/device", true)]
    [InlineData("https://example.com/device", false)]
    [InlineData("https://x.ai.example.com/device", false)]
    [InlineData("http://accounts.x.ai/device", false)]
    public void VerificationPageMustBeOnTheStartSiteOrAListedOne(string url, bool trusted) =>
        Assert.Equal(trusted, VerificationUrl.IsTrusted(new Uri(url), Start, ["grok.com"]));

    [Theory]
    [InlineData("https://octocorp.ghe.com/login/device", true)]
    [InlineData("https://github.com/login/device", true)]
    [InlineData("https://othercorp.ghe.com/login/device", false)]
    public void AnotherGheTenantIsAnotherSite(string url, bool trusted) =>
        Assert.Equal(trusted, VerificationUrl.IsTrusted(new Uri(url), new Uri("https://octocorp.ghe.com/login/device/code"), ["github.com"]));

    [Theory]
    [InlineData("NaN")]
    [InlineData("Infinity")]
    [InlineData("1e300")]
    public void AnAbsurdRetryAfterIsClampedInsteadOfThrowing(string header)
    {
        var r = new HttpResult(429, new Dictionary<string, string> { ["retry-after"] = header }, []);
        var wait = ProviderException.RetryAfterOf(r)!.Value;
        Assert.InRange(wait.TotalSeconds, 0, ServerTime.MaxLifetimeSeconds);
        _ = TestCtx.Now + wait;
    }

    [Fact]
    public void NoVerificationPageIsNotTrusted() => Assert.False(VerificationUrl.IsTrusted(null, Start));

    [Theory]
    [InlineData("https://claude.ai/oauth", true)]
    [InlineData("http://claude.ai/oauth", false)]
    [InlineData("file:///C:/Windows/System32/calc.exe", false)]
    [InlineData("javascript:alert(1)", false)]
    public void BrowserOpensOnlyHttpsLinks(string url, bool safe) => Assert.Equal(safe, BrowserLauncher.IsSafe(new Uri(url)));

    [Fact]
    public async Task PlainHttpToAnotherMachineIsRefusedBeforeConnecting()
    {
        var e = await Assert.ThrowsAsync<ProviderException>(() => new NetHttp().SendAsync(HttpRequestSpec.Get("http://example.invalid/usage")));
        Assert.Equal(ProviderErrorKind.Unreachable, e.Kind);
    }

    [Theory]
    [InlineData("http://user:secret@proxy.local:8080", "http://proxy.local:8080", true)]
    [InlineData("  socks5://127.0.0.1:1080 ", "socks5://127.0.0.1:1080", false)]
    [InlineData("", "", false)]
    [InlineData("not a url", "not a url", false)]
    [InlineData("user:pw@proxy.local:8080", "proxy.local:8080", true)]
    public void ProxySettingKeepsNoCredentials(string raw, string expected, bool had) =>
        Assert.Equal((expected, had), ProxySetting.Sanitize(raw));
}

public sealed class LoopbackCallbackTests
{
    [Fact]
    public async Task WrongStateAndWrongPathAreRefusedAndTheWaitGoesOn()
    {
        using var server = LoopbackServer.Start(path: "/cb");
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var wait = server.WaitAsync("good", cts.Token);
        using var client = new HttpClient();
        var root = $"http://localhost:{server.Port}";

        Assert.Equal(HttpStatusCode.BadRequest, (await client.GetAsync($"{root}/cb?state=bad&code=x", cts.Token)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"{root}/other?state=good&code=x", cts.Token)).StatusCode);
        Assert.False(wait.IsCompleted);

        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync($"{root}/cb?state=good&code=abc", cts.Token)).StatusCode);
        var query = await wait;
        Assert.Equal("abc", query["code"]);
    }
}

[Collection("AppHome")]
[System.Runtime.Versioning.SupportedOSPlatform("windows")]
public sealed class VaultTests
{
    [Fact]
    public void ACorruptOrForeignFileReadsAsSignedOut()
    {
        using var home = new TempHome();
        var id = Guid.NewGuid();
        File.WriteAllBytes(Path.Combine(AppPaths.Credentials, id.ToString("N") + ".bin"), [1, 2, 3, 4]);
        Assert.Null(new CredentialVault().Load(id));
    }

    [Fact]
    public void DeleteAlsoRemovesALeftoverTempCopy()
    {
        using var home = new TempHome();
        var id = Guid.NewGuid();
        var bin = Path.Combine(AppPaths.Credentials, id.ToString("N") + ".bin");
        File.WriteAllBytes(bin, [1]);
        File.WriteAllBytes(bin + ".tmp", [2]);
        new CredentialVault().Delete(id);
        Assert.False(File.Exists(bin));
        Assert.False(File.Exists(bin + ".tmp"));
    }
}
