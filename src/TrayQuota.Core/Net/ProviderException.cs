using TrayQuota.Core.Models;

namespace TrayQuota.Core.Net;

public enum ProviderErrorKind
{
    SignInExpired, KeyRejected, RateLimited, Unreachable, Offline, InvalidResponse, RequestFailed, Unavailable
}

/// Every provider failure. Message is user-facing (never contains credentials or response bodies).
public sealed class ProviderException : Exception
{
    public ProviderErrorKind Kind { get; }
    public TimeSpan? RetryAfter { get; }
    public int? Status { get; }

    public ProviderException(ProviderErrorKind kind, string message, TimeSpan? retryAfter = null, int? status = null) : base(message)
    {
        Kind = kind;
        RetryAfter = retryAfter;
        Status = status;
    }

    public static ProviderException SignInExpired(ProviderKind kind) =>
        new(ProviderErrorKind.SignInExpired, $"{kind.DisplayName()} sign-in expired. Sign in again to keep reading usage.");

    public static ProviderException KeyRejected(string message) =>
        new(ProviderErrorKind.KeyRejected, $"{message} Replace it on the account's page.");

    public static ProviderException Invalid() =>
        new(ProviderErrorKind.InvalidResponse, "The provider returned an invalid response.");

    public static ProviderException Unavailable(string message) => new(ProviderErrorKind.Unavailable, message);

    public static ProviderException RateLimited(TimeSpan? retryAfter) =>
        new(ProviderErrorKind.RateLimited, "The provider asked TrayQuota to wait before asking again.", retryAfter, 429);

    public static ProviderException Failed(int status) =>
        new(ProviderErrorKind.RequestFailed, $"The provider request failed (HTTP {status}).", status: status);

    /// 401, or 403 that isn't GitHub's rate limit.
    public static bool IsAuthFailure(HttpResult r) => r.Status == 401 || (r.Status == 403 && !IsRateLimit(r));

    /// 429, or GitHub's 403 with x-ratelimit-remaining: 0 or retry-after.
    public static bool IsRateLimit(HttpResult r) =>
        r.Status == 429 || (r.Status == 403 && (r.Header("x-ratelimit-remaining") == "0" || r.Header("retry-after") != null));

    /// Retry-After as seconds or an HTTP date.
    public static TimeSpan? RetryAfterOf(HttpResult r, DateTimeOffset? now = null)
    {
        var v = r.Header("retry-after");
        if (v == null) return null;
        if (double.TryParse(v, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var s))
            return TimeSpan.FromSeconds(ServerTime.Clamp(s, 0, ServerTime.MaxLifetimeSeconds));
        if (DateTimeOffset.TryParse(v, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AssumeUniversal, out var d))
        {
            var wait = d - (now ?? DateTimeOffset.UtcNow);
            return TimeSpan.FromSeconds(ServerTime.Clamp(wait.TotalSeconds, 0, ServerTime.MaxLifetimeSeconds));
        }
        return null;
    }

    /// Throws the matching error for a non-2xx answer: rate limit, refused sign-in/key, or HTTP failure.
    public static void RequireSuccess(HttpResult r, ProviderKind kind, AuthMethod auth = AuthMethod.OAuth)
    {
        if (r.IsSuccess) return;
        if (IsRateLimit(r)) throw RateLimited(RetryAfterOf(r));
        if (IsAuthFailure(r))
            throw auth switch
            {
                AuthMethod.OAuth => SignInExpired(kind),
                AuthMethod.ApiKey => KeyRejected($"{kind.DisplayName()} rejected the API key."),
                _ => KeyRejected("GitHub rejected the token."),
            };
        throw Failed(r.Status);
    }
}

/// Sign-in failures, shown in the add-account sheet.
public sealed class LoginException(string message) : Exception(message)
{
    public static LoginException Cancelled() => new("Sign-in was cancelled.");
    public static LoginException Invalid() => new("The sign-in service returned an invalid response.");
    public static LoginException Failed(int status) => new($"Sign-in failed with HTTP {status}.");
    public static LoginException InvalidState() => new("The sign-in response did not match this request.");
}
