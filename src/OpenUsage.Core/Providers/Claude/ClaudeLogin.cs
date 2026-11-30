using OpenUsage.Core.Net;

namespace OpenUsage.Core.Providers.Claude;

// STUB: replaced by the port of the upstream Claude sign-in.
public sealed class ClaudeLogin(IHttp http) : IProviderLogin
{
    private readonly IHttp _http = http;
    public Task<LoginResult> LoginAsync(ILoginUi ui, CancellationToken ct) => throw new NotImplementedException();
}
