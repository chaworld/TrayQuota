using TrayQuota.Core.Models;
using TrayQuota.Core.Net;

namespace TrayQuota.Core.Providers.Copilot;

/// Adds an organization's Copilot billing as its own account, checked with one read of the report. The token
/// (from an owner or billing manager) is stored as an API-key credential; the organization lives on the account.
public sealed class CopilotOrgLogin(IHttp http) : IProviderLogin
{
    private readonly IHttp _http = http;

    public async Task<LoginResult> LoginAsync(ILoginUi ui, CancellationToken ct)
    {
        var organization = (await ui.AskTextAsync("GitHub Organization", "The organization's name, like octocorp", false, ct).ConfigureAwait(false))?.Trim();
        if (string.IsNullOrEmpty(organization)) throw LoginException.Cancelled();
        var token = (await ui.AskTextAsync("GitHub Token",
            "A token from an owner or billing manager of the organization that can read billing", true, ct).ConfigureAwait(false))?.Trim();
        if (string.IsNullOrEmpty(token)) throw LoginException.Cancelled();
        try
        {
            await new CopilotUsageClient(_http).OrganizationUsageAsync(organization, token, ct).ConfigureAwait(false);
        }
        catch (ProviderException e) when (e.Kind == ProviderErrorKind.KeyRejected)
        {
            throw ProviderException.Unavailable("GitHub rejected the token.");
        }
        return new LoginResult(organization, new ApiKeyCredential(token), Organization: organization);
    }
}
