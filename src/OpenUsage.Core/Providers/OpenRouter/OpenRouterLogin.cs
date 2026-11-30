using OpenUsage.Core.Net;

namespace OpenUsage.Core.Providers.OpenRouter;

// STUB: replaced by the port of the upstream OpenRouter sign-in.
public sealed class OpenRouterLogin(IHttp http) : IProviderLogin
{
    private readonly IHttp _http = http;
    public Task<LoginResult> LoginAsync(ILoginUi ui, CancellationToken ct) => throw new NotImplementedException();
}
