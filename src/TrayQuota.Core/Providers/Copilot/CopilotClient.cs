using TrayQuota.Core.Models;
using TrayQuota.Core.Net;
using TrayQuota.Core.Providers.Cursor;

namespace TrayQuota.Core.Providers.Copilot;

/// Where a Copilot seat signs in: github.com, or a company's GitHub Enterprise Cloud domain on GHE.com.
/// Self-hosted GitHub Enterprise Server is not supported. (Port of GitHubDomain.)
public sealed record GitHubDomain(string? Enterprise)
{
    public const string InvalidMessage = "TrayQuota works with GitHub Enterprise on GHE.com. Enter an address like octocorp.ghe.com.";
    public static readonly GitHubDomain GitHub = new((string?)null);

    /// What an account saves: github.com saves none.
    public string? Saved => Enterprise;
    public string Host => Enterprise ?? "github.com";

    /// The saved domain, checked again: accounts.json is plain text, and the GitHub token goes to this host.
    public static GitHubDomain FromSaved(string? domain) => domain == null ? GitHub
        : Parse(domain) ?? throw new ProviderException(ProviderErrorKind.RequestFailed, "This account's GitHub domain isn't valid. Remove the account and add it again.");

    /// Reads a typed or pasted address. It trims and lowercases it and drops the scheme and path, so a pasted
    /// link works. Blank or github.com is github.com, and a bare name is {name}.ghe.com. Any other address is
    /// not a GHE.com domain (null).
    public static GitHubDomain? Parse(string? input)
    {
        var host = (input ?? "").Trim().ToLowerInvariant();
        var scheme = host.IndexOf("://", StringComparison.Ordinal);
        if (scheme >= 0) host = host[(scheme + 3)..];
        var end = host.IndexOfAny(['/', '?', '#']);
        if (end >= 0) host = host[..end];
        if (host.Length == 0 || host is "github.com" or "www.github.com") return GitHub;
        if (!host.Contains('.')) host += ".ghe.com";
        const string suffix = ".ghe.com";
        if (!host.EndsWith(suffix, StringComparison.Ordinal)) return null;
        var name = host[..^suffix.Length];
        if (name.Length == 0 || name.StartsWith('-') || name.EndsWith('-') ||
            !name.All(c => c is >= 'a' and <= 'z' or >= '0' and <= '9' or '-')) return null;
        return new GitHubDomain(host);
    }

    public Uri WebUrl(string path) => new($"https://{Host}{path}");

    /// GitHub's API lives on api. of the same domain: api.github.com, or api.{name}.ghe.com.
    public Uri ApiUrl(string path) => new($"https://api.{Host}{path}");
}

/// Port of CopilotUsageClient: GitHub's internal Copilot usage endpoint and the org billing report.
public sealed class CopilotUsageClient(IHttp http)
{
    /// Mirrors the headers the official Copilot client sends; Authorization uses the `token` scheme (not
    /// Bearer), which is what /copilot_internal/user accepts.
    public Task<HttpResult> FetchUsageAsync(string token, GitHubDomain domain, CancellationToken ct) =>
        http.SendAsync(new HttpRequestSpec("GET", domain.ApiUrl("/copilot_internal/user"), new Dictionary<string, string>
        {
            ["Authorization"] = "token " + token,
            ["Accept"] = "application/json",
            ["Editor-Version"] = "vscode/1.96.2",
            ["Editor-Plugin-Version"] = "copilot-chat/0.26.7",
            ["User-Agent"] = "GitHubCopilotChat/0.26.7",
            ["X-Github-Api-Version"] = "2025-04-01",
        }, null, 15), ct);

    public static string OrganizationUsageUrl(string organization) =>
        $"https://api.github.com/organizations/{Uri.EscapeDataString(organization)}/settings/billing/ai_credit/usage";

    /// One organization's Copilot credits and spend this month, read with a token from an owner or billing
    /// manager of the organization: the Copilot sign-in itself cannot read organization billing.
    public async Task<List<MetricLine>> OrganizationUsageAsync(string organization, string token, CancellationToken ct)
    {
        var response = await http.SendAsync(new HttpRequestSpec("GET", new Uri(OrganizationUsageUrl(organization)), new Dictionary<string, string>
        {
            ["Authorization"] = "Bearer " + token,
            ["Accept"] = "application/vnd.github+json",
            ["User-Agent"] = "TrayQuota",
            ["X-GitHub-Api-Version"] = "2022-11-28",
        }, null, 15), ct).ConfigureAwait(false);
        if (ProviderException.IsAuthFailure(response)) throw ProviderException.KeyRejected("GitHub rejected the token.");
        if (response.Status == 404)
            throw ProviderException.Unavailable($"GitHub has no organization “{organization}” this token can read.");
        if (!response.IsSuccess)
        {
            if (ProviderException.IsRateLimit(response)) throw ProviderException.RateLimited(ProviderException.RetryAfterOf(response));
            throw ProviderException.Failed(response.Status);
        }
        return CopilotOrgBillingMapper.UsageLines(response) ?? throw ProviderException.Invalid();
    }
}
