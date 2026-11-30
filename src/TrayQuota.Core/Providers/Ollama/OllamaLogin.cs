using TrayQuota.Core.Models;
using TrayQuota.Core.Net;
using TrayQuota.Core.Providers.Grok;

namespace TrayQuota.Core.Providers.Ollama;

/// API-key sign-in (port of upstream APIKeyLogin for Ollama): one usage read proves the key, and the account
/// takes the email `/api/me` reports.
public sealed class OllamaLogin(IHttp http) : IProviderLogin
{
    private readonly IHttp _http = http;

    public async Task<LoginResult> LoginAsync(ILoginUi ui, CancellationToken ct)
    {
        var (key, _) = await ApiKeyLoginKit.AskAndValidateAsync(ui, ProviderKind.Ollama, _http, ct).ConfigureAwait(false);
        // ApiKeyLogins.ValidateAsync keeps the account body to itself, so the email costs one more /api/me read.
        string? email = null;
        try
        {
            email = OllamaUsageMapper.Email(await new OllamaUsageClient(_http).FetchAccountAsync(key, ct).ConfigureAwait(false));
        }
        catch (ProviderException e)
        {
            AppLog.Warn($"ollama account read failed: {e.Message}");
        }
        if (email == null) AppLog.Warn("ollama account read reported no email, naming the account Ollama");
        return new LoginResult(email ?? ProviderKind.Ollama.DisplayName(), new ApiKeyCredential(key));
    }
}
