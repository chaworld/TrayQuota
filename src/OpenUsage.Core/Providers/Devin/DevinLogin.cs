using OpenUsage.Core.Net;

namespace OpenUsage.Core.Providers.Devin;

// STUB: replaced by the port of the upstream Devin sign-in.
public sealed class DevinLogin(IHttp http) : IProviderLogin
{
    private readonly IHttp _http = http;
    public Task<LoginResult> LoginAsync(ILoginUi ui, CancellationToken ct) => throw new NotImplementedException();
}
