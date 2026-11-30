using OpenUsage.Core.Net;

namespace OpenUsage.Core.Providers.Zai;

// STUB: replaced by the port of the upstream Zai sign-in.
public sealed class ZaiLogin(IHttp http) : IProviderLogin
{
    private readonly IHttp _http = http;
    public Task<LoginResult> LoginAsync(ILoginUi ui, CancellationToken ct) => throw new NotImplementedException();
}
