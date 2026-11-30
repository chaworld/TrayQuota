using OpenUsage.Core.Net;

namespace OpenUsage.Core.Providers.Ollama;

/// Port of upstream OllamaUsageClient.
internal sealed class OllamaUsageClient(IHttp http)
{
    public const string Host = "https://ollama.com";

    public Task<HttpResult> FetchBalanceAsync(string apiKey, CancellationToken ct) => SendAsync("GET", "/api/balance", apiKey, ct);

    /// `range` is 7d or 30d: whole UTC days back from today, plus today so far.
    public Task<HttpResult> FetchUsageAsync(string apiKey, string range, CancellationToken ct) =>
        SendAsync("GET", $"/api/usage?range={range}&group_by=model", apiKey, ct);

    public Task<HttpResult> FetchAccountAsync(string apiKey, CancellationToken ct) => SendAsync("POST", "/api/me", apiKey, ct);

    private Task<HttpResult> SendAsync(string method, string path, string apiKey, CancellationToken ct) =>
        http.SendAsync(new HttpRequestSpec(method, new Uri(Host + path),
            new Dictionary<string, string> { ["Authorization"] = $"Bearer {apiKey}", ["Accept"] = "application/json" }), ct);
}
