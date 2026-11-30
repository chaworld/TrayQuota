using System.Text.Json.Nodes;
using System.Web;
using TrayQuota.Core.Models;
using TrayQuota.Core.Net;
using TrayQuota.Core.Providers.Cursor;

namespace TrayQuota.Core.Providers.Devin;

/// Devin accounts sign in the way the Devin CLI does: PKCE in the browser with a loopback callback, then a
/// code exchange that returns the session token the Devin API servers take as an API key. Devin accepts only
/// http://127.0.0.1:{any port}/callback as the redirect; it refuses localhost and other paths.
public sealed class DevinLogin(IHttp http) : IProviderLogin
{
    public const string AuthorizeUrl = "https://app.devin.ai/auth/cli/continue";
    public const string TokenUrl = "https://api.devin.ai/auth/cli/token";
    public const string SessionTokenPrefix = "devin-session-token$";
    private const string Host = "127.0.0.1";
    private readonly IHttp _http = http;

    public async Task<LoginResult> LoginAsync(ILoginUi ui, CancellationToken ct)
    {
        var pkce = PkcePair.Create();
        var state = Guid.NewGuid().ToString().ToUpperInvariant();
        using var server = LoopbackServer.Start(host: Host);
        var query = new (string, string)[]
        {
            ("redirect_uri", server.RedirectUri(Host)),
            ("state", state),
            ("prompt", "select_account"),
            ("code_challenge", pkce.Challenge),
            ("code_challenge_method", "S256"),
            ("cli_pkce_marker", "1"),
        };
        var authorize = new Uri(AuthorizeUrl + "?" + string.Join("&", query.Select(q => $"{HttpUtility.UrlEncode(q.Item1)}={HttpUtility.UrlEncode(q.Item2)}")));
        await ui.ShowBrowserAsync(authorize, false).ConfigureAwait(false);
        BrowserLauncher.Open(authorize);
        var callback = await server.WaitAsync(state, ct).ConfigureAwait(false);
        if (!callback.TryGetValue("state", out var gotState) || gotState != state) throw LoginException.InvalidState();
        if (callback.TryGetValue("error", out var error)) throw new LoginException($"Authorization failed: {OAuthResponses.SafeError(error)}");
        if (!callback.TryGetValue("code", out var code) || code.Length == 0) throw new LoginException("The sign-in callback request was invalid.");

        var exchange = await _http.SendAsync(HttpRequestSpec.PostJson(TokenUrl, new Dictionary<string, string>
        {
            ["code"] = code,
            ["code_verifier"] = pkce.Verifier,
        }), ct).ConfigureAwait(false);
        if (!exchange.IsSuccess)
        {
            AppLog.Error($"devin code exchange failed with HTTP {exchange.Status}");
            throw new LoginException("Devin didn’t accept the sign-in. Click Try Again to sign in again.");
        }
        var token = PortJson.Str((exchange.Json() as JsonObject)?["token"]) ?? throw LoginException.Invalid();
        if (token.Length == 0) throw LoginException.Invalid();
        var tokens = new OAuthTokens(token.StartsWith(SessionTokenPrefix, StringComparison.Ordinal) ? token : SessionTokenPrefix + token);

        var status = await new DevinUsageClient(_http).FetchUserStatusAsync(tokens, ct).ConfigureAwait(false);
        if (!status.IsSuccess)
        {
            AppLog.Error($"devin user status read failed with HTTP {status.Status} after sign-in");
            throw new LoginException("Devin signed you in but didn’t return your account. Click Try Again to sign in again.");
        }
        var user = PortJson.Obj(status.Json() as JsonObject, "userStatus") ?? throw LoginException.Invalid();
        var email = PortJson.Str(user["email"]);
        var teamId = PortJson.Str(user["teamId"]);
        if (email != null)
            tokens = tokens.WithExtra(OAuthTokens.IdentityKey, teamId != null ? $"devin:{email}/{teamId}" : $"devin:{email}");
        return new LoginResult(email ?? "Devin Account", new OAuthCredential(tokens));
    }
}
