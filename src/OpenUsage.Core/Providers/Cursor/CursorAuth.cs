using OpenUsage.Core.Models;
using OpenUsage.Core.Net;
using static OpenUsage.Core.Providers.Cursor.PortJson;

namespace OpenUsage.Core.Providers.Cursor;

/// Cursor's access token is a 60-day JWT that is also its refresh token, so the sign-in dies at that JWT's
/// exp. Renewing a week early keeps the account alive when the PC is off around expiry.
public static class CursorAuth
{
    public static readonly TimeSpan RefreshLead = TimeSpan.FromDays(7);
    private const string HoldKey = "cursor.earlyRenewalNotBefore";

    /// Trades the refresh token at /oauth/token for a new 60-day access token. Cursor answers with
    /// access_token and no refresh_token; the new JWT then works as the next refresh token.
    /// shouldLogout means Cursor ended the session.
    public static readonly RefreshGrant Grant = async (refreshToken, http, now, ct) =>
    {
        var response = await new CursorUsageClient(http).RefreshTokenAsync(refreshToken, ct).ConfigureAwait(false);
        if (Bool(ParseObject(response)?["shouldLogout"]) == true) throw ProviderException.SignInExpired(ProviderKind.Cursor);
        var token = ParseRenewal(response, ProviderKind.Cursor);
        return new OAuthGrant(token.AccessToken, token.RefreshToken ?? token.AccessToken, JwtExpiry(token.AccessToken));
    };

    /// The tokens, renewed first in the last 7 days of the JWT. While the token is still valid, a failed early
    /// renewal keeps it (a rate-limited one isn't retried before its Retry-After); an expired token's failure
    /// is thrown.
    public static async Task<OAuthTokens> TokensAsync(ProviderContext ctx, AccountCredential credential, CancellationToken ct)
    {
        var tokens = OAuthHelper.TokensOf(credential);
        var hadExpiry = tokens.ExpiresAt != null;
        tokens = tokens with { ExpiresAt = tokens.ExpiresAt ?? JwtExpiry(tokens.AccessToken) };
        if (tokens.ExpiresAt is not { } expiresAt) return tokens;
        var now = ctx.Now();
        var notBefore = ctx.State.Get<Holder>(HoldKey)?.NotBefore ?? DateTimeOffset.MinValue;
        var held = expiresAt > now && now < notBefore;
        if (expiresAt - RefreshLead <= now && !held)
        {
            try
            {
                return await ctx.OAuth.RenewAsync(tokens, Grant, ct).ConfigureAwait(false);
            }
            catch (Exception e) when (expiresAt > ctx.Now() && e is not OperationCanceledException)
            {
                if (e is ProviderException { Kind: ProviderErrorKind.RateLimited } rl)
                    ctx.State.Set(HoldKey, new Holder(ctx.Now() + (rl.RetryAfter ?? TimeSpan.FromMinutes(5))));
                AppLog.Warn($"{ctx.Account.CardId} early token refresh failed; keeping the current token: {e.Message}");
            }
        }
        if (!hadExpiry) await ctx.Credentials.SaveAsync(new OAuthCredential(tokens), ct).ConfigureAwait(false);
        return tokens;
    }

    private sealed record Holder(DateTimeOffset NotBefore);
}
