using TrayQuota.Core.Models;
using TrayQuota.Core.Providers;

namespace TrayQuota.Core.Net;

/// What a token endpoint granted.
public sealed record OAuthGrant(string AccessToken, string? RefreshToken, DateTimeOffset? ExpiresAt);

/// Renews with a refresh token. Throw ProviderException(SignInExpired) when the endpoint refuses it.
public delegate Task<OAuthGrant> RefreshGrant(string refreshToken, IHttp http, DateTimeOffset now, CancellationToken ct);

/// Per-account sign-in renewal (port of AccountProviderRuntime.freshTokens / authorizedRead / renewedTokens).
public sealed class OAuthHelper
{
    private readonly Account _account;
    private readonly ICredentialAccess _credentials;
    private readonly IHttp _http;
    private readonly Func<DateTimeOffset> _now;
    private readonly object _gate = new();
    private Task<OAuthTokens>? _renewal;
    private DateTimeOffset _earlyRenewalNotBefore = DateTimeOffset.MinValue;

    public OAuthHelper(Account account, ICredentialAccess credentials, IHttp http, Func<DateTimeOffset> now)
    {
        _account = account;
        _credentials = credentials;
        _http = http;
        _now = now;
    }

    public static OAuthTokens TokensOf(AccountCredential credential) =>
        credential is OAuthCredential o ? o.Tokens : throw ProviderException.Invalid();

    /// The tokens, renewed first when they expire within 5 minutes. While the current token is still valid,
    /// a failed early renewal keeps it (and a rate-limited one isn't tried again before its Retry-After).
    public async Task<OAuthTokens> FreshTokensAsync(AccountCredential credential, RefreshGrant grant, CancellationToken ct)
    {
        var tokens = TokensOf(credential);
        var now = _now();
        if (!tokens.NeedsRefresh(now) || tokens.ExpiresAt is not { } expiresAt) return tokens;
        if (expiresAt > now && now < _earlyRenewalNotBefore) return tokens;
        try
        {
            return await RenewAsync(tokens, grant, ct).ConfigureAwait(false);
        }
        catch (Exception e) when (expiresAt > _now() && e is not OperationCanceledException)
        {
            if (e is ProviderException { Kind: ProviderErrorKind.RateLimited } rl)
                _earlyRenewalNotBefore = _now() + (rl.RetryAfter ?? TimeSpan.FromMinutes(5));
            AppLog.Warn($"{_account.CardId} early token renewal failed; keeping the current token: {e.Message}");
            return tokens;
        }
    }

    /// The usage read, with the sign-in renewed once when the provider answers 401. A second 401 is the
    /// expired sign-in (the caller's RequireSuccess turns it into SignInExpired).
    public async Task<(OAuthTokens Tokens, HttpResult Response)> AuthorizedReadAsync(
        AccountCredential credential, RefreshGrant grant, Func<OAuthTokens, Task<HttpResult>> read, CancellationToken ct)
    {
        var tokens = await FreshTokensAsync(credential, grant, ct).ConfigureAwait(false);
        var response = await read(tokens).ConfigureAwait(false);
        if (response.Status != 401 || tokens.RefreshToken == null) return (tokens, response);
        AppLog.Debug($"{_account.CardId} usage read unauthorized; renewing the sign-in once");
        tokens = await RenewAsync(tokens, grant, ct).ConfigureAwait(false);
        response = await read(tokens).ConfigureAwait(false);
        return (tokens, response);
    }

    /// Renews now. One renewal at a time per account: a later caller awaits the one in flight, and when the
    /// stored token already differs from the caller's (another renewal replaced it) the stored one is used.
    public Task<OAuthTokens> RenewAsync(OAuthTokens tokens, RefreshGrant grant, CancellationToken ct)
    {
        lock (_gate)
        {
            if (_renewal != null) return _renewal;
            _renewal = RenewCoreAsync(tokens, grant, ct);
            return _renewal;
        }
    }

    private async Task<OAuthTokens> RenewCoreAsync(OAuthTokens tokens, RefreshGrant grant, CancellationToken ct)
    {
        try
        {
            if (await _credentials.LoadAsync(ct).ConfigureAwait(false) is OAuthCredential stored &&
                stored.Tokens.AccessToken != tokens.AccessToken)
                return stored.Tokens;
            if (tokens.RefreshToken == null) return tokens;
            var granted = await grant(tokens.RefreshToken, _http, _now(), ct).ConfigureAwait(false);
            var renewed = tokens with
            {
                AccessToken = granted.AccessToken,
                RefreshToken = granted.RefreshToken ?? tokens.RefreshToken,
                ExpiresAt = granted.ExpiresAt,
            };
            await _credentials.SaveAsync(new OAuthCredential(renewed), ct).ConfigureAwait(false);
            return renewed;
        }
        finally
        {
            lock (_gate) _renewal = null;
        }
    }
}
