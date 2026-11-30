using OpenUsage.Core.Models;
using OpenUsage.Core.Net;
using OpenUsage.Core.Providers.Grok;

namespace OpenUsage.Core.Providers.OpenRouter;

/// API-key sign-in (port of upstream APIKeyLogin): one usage read proves the key; the account is named
/// "OpenRouter Account".
public sealed class OpenRouterLogin(IHttp http) : IProviderLogin
{
    private readonly IHttp _http = http;

    public async Task<LoginResult> LoginAsync(ILoginUi ui, CancellationToken ct)
    {
        var (key, _) = await ApiKeyLoginKit.AskAndValidateAsync(ui, ProviderKind.OpenRouter, _http, ct).ConfigureAwait(false);
        return new LoginResult(ApiKeyLoginKit.DefaultLabel(ProviderKind.OpenRouter), new ApiKeyCredential(key));
    }
}
