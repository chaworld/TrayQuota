using TrayQuota.Core.Models;
using TrayQuota.Core.Net;
using TrayQuota.Core.Providers.Grok;

namespace TrayQuota.Core.Providers.Muse;

/// Muse Code's device sign-in under the Muse CLI's own public client (port of upstream MuseLogin). It sends
/// no scope, and returns a `dca:` token with no refresh token; the account takes the email Muse reports.
public sealed class MuseLogin(IHttp http) : IProviderLogin
{
    public const string ClientId = "1031625952748946";
    private readonly IHttp _http = http;

    public async Task<LoginResult> LoginAsync(ILoginUi ui, CancellationToken ct)
    {
        var token = await DeviceAuthorization.RunAsync(_http, ui, ct, "Meta",
            "https://auth.meta.com/oidc/device/authorization/", "https://auth.meta.com/oidc/device/token/",
            ClientId, null, "Meta device sign-in was denied.", extraSites: ["meta.ai"]).ConfigureAwait(false);
        var account = await new MuseUsageClient(_http).AccountAsync(token.AccessToken, ct).ConfigureAwait(false);
        var email = ParseKit.NilIfEmpty(account.Email?.Trim(' ', '\t'));
        var extras = new Dictionary<string, string>();
        if (email != null) extras[OAuthTokens.IdentityKey] = $"muse:{email}";
        return new LoginResult(email ?? ProviderKind.Muse.DisplayName(),
            new OAuthCredential(new OAuthTokens(token.AccessToken, Extras: extras.Count == 0 ? null : extras)));
    }
}
