using OpenUsage.Core.Net;

namespace OpenUsage.Core.Providers.Cursor;

// STUB: replaced by the port of the upstream Cursor sign-in.
public sealed class CursorLogin(IHttp http) : IProviderLogin
{
    private readonly IHttp _http = http;
    public Task<LoginResult> LoginAsync(ILoginUi ui, CancellationToken ct) => throw new NotImplementedException();
}
