using OpenUsage.Core.Net;

namespace OpenUsage.Core.Providers.OpenCode;

/// Port of upstream OpenCodeUsageClient.
internal sealed class OpenCodeUsageClient(IHttp http)
{
    public const string UsageUrl = "https://opencode.ai/zen/go/v1/usage";
    /// The Go subscription as OpenCode Console's own Go page reads it. It names the plan as `product`.
    public const string GoStatusUrl = "https://opencode.ai/console/api/go/status";

    /// Takes either an API key or a Console sign-in's access token, with the workspace the sign-in chose.
    public Task<HttpResult> FetchUsageAsync(string token, string? orgId, CancellationToken ct)
    {
        var headers = new Dictionary<string, string> { ["Accept"] = "application/json", ["Authorization"] = $"Bearer {token}" };
        if (orgId != null) headers["x-opencode-org-id"] = orgId;
        return http.SendAsync(new HttpRequestSpec("GET", new Uri(UsageUrl), headers), ct);
    }

    public Task<HttpResult> FetchGoStatusAsync(string accessToken, string? orgId, CancellationToken ct)
    {
        var headers = new Dictionary<string, string> { ["Accept"] = "application/json", ["Authorization"] = $"Bearer {accessToken}" };
        if (orgId != null) headers["x-org-id"] = orgId;
        return http.SendAsync(new HttpRequestSpec("GET", new Uri(GoStatusUrl), headers), ct);
    }
}
