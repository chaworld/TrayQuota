using OpenUsage.Core.Net;

namespace OpenUsage.Core.Providers.Codex;

// STUB: replaced by the port of the upstream Codex sign-in.
public sealed class CodexLogin(IHttp http) : IProviderLogin
{
    private readonly IHttp _http = http;
    public Task<LoginResult> LoginAsync(ILoginUi ui, CancellationToken ct) => throw new NotImplementedException();
}
