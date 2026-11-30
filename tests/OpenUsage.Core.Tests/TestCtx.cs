using OpenUsage.Core.Models;
using OpenUsage.Core.Net;
using OpenUsage.Core.Providers;

namespace OpenUsage.Core.Tests;

/// Builds a ProviderContext over a FakeHttp and an in-memory credential.
public static class TestCtx
{
    public static readonly DateTimeOffset Now = new(2026, 7, 13, 1, 40, 0, TimeSpan.Zero);

    public static (ProviderContext Ctx, MemoryCredentials Creds) For(
        Account account, AccountCredential credential, IHttp http, DateTimeOffset? now = null, bool forced = false,
        ProviderState? state = null, ProviderSnapshot? last = null)
    {
        var creds = new MemoryCredentials(credential);
        var clock = now ?? Now;
        var ctx = new ProviderContext
        {
            Account = account,
            Http = http,
            Credentials = creds,
            State = state ?? new ProviderState(),
            OAuth = new OAuthHelper(account, creds, http, () => clock),
            Now = () => clock,
            Forced = forced,
            LastSnapshot = last,
        };
        return (ctx, creds);
    }

    public static Account AccountOf(ProviderKind kind, string label = "test@example.com", string? org = null, string? domain = null) =>
        new(Guid.Parse("1a2b3c4d-0000-0000-0000-000000000000"), kind, label, org, domain, Now);

    public static OAuthCredential OAuth(string access = "access", string? refresh = "refresh", DateTimeOffset? expiresAt = null,
        Dictionary<string, string>? extras = null) =>
        new(new OAuthTokens(access, refresh, expiresAt ?? Now.AddHours(1), extras));

    public static T Line<T>(ProviderSnapshot s, string label) where T : MetricLine =>
        s.Lines.OfType<T>().FirstOrDefault(l => l.Label == label) ?? throw new Xunit.Sdk.XunitException($"no {typeof(T).Name} '{label}' in [{string.Join(", ", s.Lines.Select(l => l.Label))}]");
}

/// A scripted ILoginUi for login tests.
public sealed class FakeLoginUi : ILoginUi
{
    public Queue<string?> Answers { get; } = new();
    public Queue<string> Pasted { get; } = new();
    public List<Uri> BrowserUrls { get; } = new();
    public List<(string Code, Uri Url)> DeviceCodes { get; } = new();

    public Task ShowBrowserAsync(Uri url, bool acceptsPastedCode) { BrowserUrls.Add(url); return Task.CompletedTask; }
    public Task ShowDeviceCodeAsync(string userCode, Uri verificationUrl) { DeviceCodes.Add((userCode, verificationUrl)); return Task.CompletedTask; }
    public async Task<string> NextPastedCodeAsync(CancellationToken ct)
    {
        if (Pasted.Count > 0) return Pasted.Dequeue();
        await Task.Delay(Timeout.Infinite, ct);
        throw new OperationCanceledException();
    }
    public Task<string?> AskTextAsync(string title, string hint, bool secret, CancellationToken ct) =>
        Task.FromResult(Answers.Count > 0 ? Answers.Dequeue() : null);
}
