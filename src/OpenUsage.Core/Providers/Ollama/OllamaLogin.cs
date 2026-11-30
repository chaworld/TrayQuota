using OpenUsage.Core.Net;

namespace OpenUsage.Core.Providers.Ollama;

// STUB: replaced by the port of the upstream Ollama sign-in.
public sealed class OllamaLogin(IHttp http) : IProviderLogin
{
    private readonly IHttp _http = http;
    public Task<LoginResult> LoginAsync(ILoginUi ui, CancellationToken ct) => throw new NotImplementedException();
}
