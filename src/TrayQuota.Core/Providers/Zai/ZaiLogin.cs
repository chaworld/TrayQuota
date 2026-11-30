using TrayQuota.Core.Models;
using TrayQuota.Core.Net;
using TrayQuota.Core.Providers.Grok;

namespace TrayQuota.Core.Providers.Zai;

/// API-key sign-in (port of upstream APIKeyLogin): one usage read proves the key; the account is named
/// "Z.ai Account".
public sealed class ZaiLogin(IHttp http) : IProviderLogin
{
    private readonly IHttp _http = http;

    public async Task<LoginResult> LoginAsync(ILoginUi ui, CancellationToken ct)
    {
        var (key, _) = await ApiKeyLoginKit.AskAndValidateAsync(ui, ProviderKind.Zai, _http, ct).ConfigureAwait(false);
        return new LoginResult(ApiKeyLoginKit.DefaultLabel(ProviderKind.Zai), new ApiKeyCredential(key));
    }
}
