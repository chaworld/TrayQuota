using System.Collections.Concurrent;
using OpenUsage.Core.Models;
using OpenUsage.Core.Net;

namespace OpenUsage.Core.Providers;

/// Reads and writes one account's stored credential.
public interface ICredentialAccess
{
    Task<AccountCredential?> LoadAsync(CancellationToken ct = default);
    Task SaveAsync(AccountCredential credential, CancellationToken ct = default);
}

/// Per-account memory that lives as long as the account's runtime (lost on relaunch).
/// Keys are "<provider>.<name>", e.g. "claude.plan".
public sealed class ProviderState
{
    private readonly ConcurrentDictionary<string, object> _values = new();

    public T GetOrAdd<T>(string key, Func<T> create) where T : notnull => (T)_values.GetOrAdd(key, _ => create());
    public T? Get<T>(string key) => _values.TryGetValue(key, out var v) && v is T t ? t : default;
    public void Set<T>(string key, T value) where T : notnull => _values[key] = value;
    public void Remove(string key) => _values.TryRemove(key, out _);
}

/// A read done at most once an hour (or on a forced refresh). Keeps the last value when a read fails.
public sealed class HourlyRead<T>
{
    public static readonly TimeSpan Interval = TimeSpan.FromHours(1);
    private DateTimeOffset? _readAt;
    public T? Value { get; private set; }
    public bool HasValue { get; private set; }

    public bool IsDue(DateTimeOffset now, bool forced) => forced || _readAt is null || now - _readAt.Value >= Interval;

    public async Task<T?> GetAsync(DateTimeOffset now, bool forced, Func<Task<T?>> read)
    {
        if (!IsDue(now, forced)) return Value;
        try
        {
            Value = await read().ConfigureAwait(false);
            HasValue = true;
            _readAt = now;
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            AppLog.Warn($"hourly read failed; keeping the last value: {e.Message}");
            _readAt = now;
        }
        return Value;
    }

    public void Record(T? value, DateTimeOffset now) { Value = value; HasValue = true; _readAt = now; }
    public void Forget() => _readAt = null;
}

public sealed class ProviderContext
{
    public required Account Account { get; init; }
    public required IHttp Http { get; init; }
    public required ICredentialAccess Credentials { get; init; }
    public required ProviderState State { get; init; }
    public required OAuthHelper OAuth { get; init; }
    public Func<DateTimeOffset> Now { get; init; } = () => DateTimeOffset.UtcNow;
    /// Ctrl+R / manual refresh: hourly reads are redone.
    public bool Forced { get; init; }
    /// The last good snapshot, if any (Muse keeps its last values, Claude restores reset grants).
    public ProviderSnapshot? LastSnapshot { get; init; }

    public async Task<AccountCredential> CredentialAsync(CancellationToken ct)
    {
        var c = await Credentials.LoadAsync(ct).ConfigureAwait(false);
        if (c != null) return c;
        throw Account.AuthMethod switch
        {
            AuthMethod.OAuth => ProviderException.SignInExpired(Account.Kind),
            AuthMethod.ApiKey => ProviderException.KeyRejected($"{Account.Kind.DisplayName()} rejected the API key."),
            _ => ProviderException.KeyRejected("GitHub rejected the token."),
        };
    }

    public ProviderSnapshot Snapshot(string? plan, List<MetricLine> lines, string? notice = null) =>
        new(Account.CardId, Account.FullName, plan, lines, notice, Now());
}

public interface IUsageProvider
{
    ProviderKind Kind { get; }

    /// Every metric the account can show, in default order. May depend on the account (Copilot org).
    IReadOnlyList<MetricDescriptor> Descriptors(Account account);

    /// One usage read. Throws ProviderException on failure.
    Task<ProviderSnapshot> ReadAsync(ProviderContext ctx, CancellationToken ct);
}

/// The UI a sign-in drives. Implemented by the add-account sheet (and by fakes in tests).
public interface ILoginUi
{
    /// Shows "sign in in your browser" (the login opens the browser itself via BrowserLauncher).
    Task ShowBrowserAsync(Uri url, bool acceptsPastedCode);
    /// Shows a device code with an Open Browser button.
    Task ShowDeviceCodeAsync(string userCode, Uri verificationUrl);
    /// The next code the user pastes (browser logins with acceptsPastedCode).
    Task<string> NextPastedCodeAsync(CancellationToken ct);
    /// Asks for one line of text (an API key, a GHE.com domain, an organization). Null = cancelled.
    Task<string?> AskTextAsync(string title, string hint, bool secret, CancellationToken ct);
}

public sealed record LoginResult(string Label, AccountCredential Credential, string? Domain = null, string? Organization = null);

public interface IProviderLogin
{
    Task<LoginResult> LoginAsync(ILoginUi ui, CancellationToken ct);
}

public enum LoginVariant { Default, CopilotOrganization }
