using OpenUsage.Core.Net;

namespace OpenUsage.Core.Providers.Antigravity;

// STUB: replaced by the port of the upstream Antigravity sign-in.
public sealed class AntigravityLogin(IHttp http) : IProviderLogin
{
    private readonly IHttp _http = http;
    public Task<LoginResult> LoginAsync(ILoginUi ui, CancellationToken ct) => throw new NotImplementedException();
}
