using OpenUsage.Core.Net;

namespace OpenUsage.Core.Providers.OpenCode;

// STUB: replaced by the port of the upstream OpenCode sign-in.
public sealed class OpenCodeLogin(IHttp http) : IProviderLogin
{
    private readonly IHttp _http = http;
    public Task<LoginResult> LoginAsync(ILoginUi ui, CancellationToken ct) => throw new NotImplementedException();
}
