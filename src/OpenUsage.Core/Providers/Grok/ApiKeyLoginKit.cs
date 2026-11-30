using OpenUsage.Core.Models;
using OpenUsage.Core.Net;

namespace OpenUsage.Core.Providers.Grok;

/// The API-key sign-in of upstream's APIKeyLogin: ask for the key, prove it with one usage read, and show a
/// rejected key as a sign-in failure (not the "replace it on the account's page" refresh error).
internal static class ApiKeyLoginKit
{
    public static async Task<(string Key, ProviderSnapshot Snapshot)> AskAndValidateAsync(
        ILoginUi ui, ProviderKind kind, IHttp http, CancellationToken ct)
    {
        var key = await ApiKeyLogins.AskKeyAsync(ui, kind, ct).ConfigureAwait(false);
        try
        {
            return (key, await ApiKeyLogins.ValidateAsync(kind, key, http, ct).ConfigureAwait(false));
        }
        catch (ProviderException e) when (e.Kind == ProviderErrorKind.KeyRejected)
        {
            throw ProviderException.Unavailable(e.Message.Replace(" Replace it on the account's page.", ""));
        }
    }

    /// "OpenRouter Account": API-key accounts other than Ollama are named after the provider.
    public static string DefaultLabel(ProviderKind kind) => kind.DisplayName() + " Account";
}
