using OpenUsage.Core.Net;

namespace OpenUsage.Core.Providers.Muse;

// STUB: replaced by the port of the upstream Muse sign-in.
public sealed class MuseLogin(IHttp http) : IProviderLogin
{
    private readonly IHttp _http = http;
    public Task<LoginResult> LoginAsync(ILoginUi ui, CancellationToken ct) => throw new NotImplementedException();
}
