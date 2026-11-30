using OpenUsage.Core.Net;

namespace OpenUsage.Core.Providers.Amp;

// STUB: replaced by the port of the upstream Amp sign-in.
public sealed class AmpLogin(IHttp http) : IProviderLogin
{
    private readonly IHttp _http = http;
    public Task<LoginResult> LoginAsync(ILoginUi ui, CancellationToken ct) => throw new NotImplementedException();
}
