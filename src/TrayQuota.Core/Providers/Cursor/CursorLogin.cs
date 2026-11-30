using System.Web;
using TrayQuota.Core.Models;
using TrayQuota.Core.Net;
using static TrayQuota.Core.Providers.Cursor.PortJson;

namespace TrayQuota.Core.Providers.Cursor;

/// Cursor's sign-in: PKCE in the browser (cursor.com/loginDeepControl), then a poll of api2.cursor.sh/auth/poll
/// until the browser step is done (port of upstream CursorLogin).
public sealed class CursorLogin(IHttp http) : IProviderLogin
{
    private readonly IHttp _http = http;

    private sealed record PolledToken(string AccessToken, string RefreshToken);

    public async Task<LoginResult> LoginAsync(ILoginUi ui, CancellationToken ct)
    {
        var pkce = PkcePair.Create();
        var uuid = Guid.NewGuid().ToString().ToUpperInvariant();
        var authorize = new Uri("https://cursor.com/loginDeepControl?" + Query(
            ("challenge", pkce.Challenge), ("uuid", uuid), ("mode", "login"), ("redirectTarget", "cli")));
        await ui.ShowBrowserAsync(authorize, false).ConfigureAwait(false);
        BrowserLauncher.Open(authorize);

        var token = await DeviceCodePoller.PollAsync(TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(300), async () =>
        {
            var url = "https://api2.cursor.sh/auth/poll?" + Query(("uuid", uuid), ("verifier", pkce.Verifier));
            var response = await _http.SendAsync(HttpRequestSpec.Get(url), ct).ConfigureAwait(false);
            if (response.IsSuccess && response.Json() is { } json &&
                Str(json["accessToken"]) is { Length: > 0 } access && Str(json["refreshToken"]) is { Length: > 0 } refresh)
                return DevicePoll<PolledToken>.Done(new PolledToken(access, refresh));
            if (response.Status is 404 or 202) return DevicePoll<PolledToken>.Pending();
            return DevicePoll<PolledToken>.Fail("Cursor sign-in failed.");
        }, ct).ConfigureAwait(false);

        var userId = CursorUsageClient.SessionOf(token.AccessToken)?.UserId;
        var extras = new Dictionary<string, string>();
        if (userId != null) extras[OAuthTokens.IdentityKey] = "cursor:" + userId;
        var label = await ProfileNameAsync(token.AccessToken, ct).ConfigureAwait(false) ?? "Cursor Account";
        return new LoginResult(label, new OAuthCredential(new OAuthTokens(
            token.AccessToken, token.RefreshToken, JwtExpiry(token.AccessToken), extras)));
    }

    private static string Query(params (string Key, string Value)[] items) =>
        string.Join("&", items.Select(i => $"{HttpUtility.UrlEncode(i.Key)}={HttpUtility.UrlEncode(i.Value)}"));

    /// The profile's email, else its name; null when the profile can't be read.
    private async Task<string?> ProfileNameAsync(string accessToken, CancellationToken ct)
    {
        try
        {
            var response = await new CursorUsageClient(_http).FetchProfileAsync(accessToken, ct).ConfigureAwait(false)
                           ?? throw LoginException.Invalid();
            if (!response.IsSuccess) throw LoginException.Failed(response.Status);
            var profile = response.Json() as System.Text.Json.Nodes.JsonObject ?? throw LoginException.Invalid();
            return new[] { Str(profile["email"]), Str(profile["name"]) }.FirstOrDefault(s => !string.IsNullOrEmpty(s));
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            AppLog.Warn($"cursor profile read failed, naming the account Cursor Account: {e.Message}");
            return null;
        }
    }
}
