using OpenUsage.Core.Net;

namespace OpenUsage.Core.Providers.Copilot;

// STUB: replaced by the port of the upstream Copilot sign-in.
public sealed class CopilotOrgLogin(IHttp http) : IProviderLogin
{
    private readonly IHttp _http = http;
    public Task<LoginResult> LoginAsync(ILoginUi ui, CancellationToken ct) => throw new NotImplementedException();
}
