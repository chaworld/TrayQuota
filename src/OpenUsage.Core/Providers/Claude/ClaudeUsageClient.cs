using System.Text.Json.Nodes;
using OpenUsage.Core.Models;
using OpenUsage.Core.Net;

namespace OpenUsage.Core.Providers.Claude;

/// The account and organization from `/api/oauth/profile`.
internal sealed record ClaudeAccountProfile(string AccountUuid, string? OrganizationUuid, string? OrganizationType, string? RateLimitTier)
{
    public string Identity => ClaudeUsageClient.Identity(AccountUuid, OrganizationUuid);
}

/// The Anthropic usage, reset-grant and profile requests (port of ClaudeUsageClient.swift).
internal sealed class ClaudeUsageClient(IHttp http)
{
    public const string UsageUrl = "https://api.anthropic.com/api/oauth/usage";
    public const string ProfileUrl = "https://api.anthropic.com/api/oauth/profile";
    public const string ResetGrantsUrl = "https://api.anthropic.com/api/oauth/usage?cedar_ember=1&skip_spend=1";

    /// Tracks Claude Code: Anthropic's grants check rejects old versions (`ineligible_reason: cli_version`).
    public const string ClaudeCodeVersion = "2.1.294";

    public static string Identity(string accountUuid, string? organizationUuid) =>
        organizationUuid == null ? accountUuid : accountUuid + "/" + organizationUuid;

    public Task<HttpResult> FetchUsageAsync(string accessToken, CancellationToken ct) => SendUsage(UsageUrl, accessToken, ct);

    /// The request Claude Code makes when it checks for a reset to offer; `cedar_ember=1` opts in to the one-off
    /// usage-limit reset grants, which the plain read returns as null. Anthropic rate-limits it hard, so it is
    /// read at most once an hour.
    public Task<HttpResult> FetchResetGrantsAsync(string accessToken, CancellationToken ct) => SendUsage(ResetGrantsUrl, accessToken, ct);

    private Task<HttpResult> SendUsage(string url, string accessToken, CancellationToken ct) =>
        http.SendAsync(new HttpRequestSpec("GET", new Uri(url), new Dictionary<string, string>
        {
            ["Authorization"] = "Bearer " + accessToken.Trim(),
            ["Accept"] = "application/json",
            ["Content-Type"] = "application/json",
            ["anthropic-beta"] = "oauth-2025-04-20",
            ["User-Agent"] = $"claude-cli/{ClaudeCodeVersion} (external, cli)",
        }, TimeoutSec: 10), ct);

    public Task<HttpResult> FetchProfileAsync(string accessToken, CancellationToken ct) =>
        http.SendAsync(new HttpRequestSpec("GET", new Uri(ProfileUrl), new Dictionary<string, string>
        {
            ["Authorization"] = "Bearer " + accessToken.Trim(),
            ["Accept"] = "application/json",
            ["anthropic-beta"] = "oauth-2025-04-20",
        }, TimeoutSec: 10), ct);

    public static ClaudeAccountProfile DecodeProfile(HttpResult r)
    {
        if (!r.IsSuccess) throw ProviderException.Failed(r.Status);
        var j = ProviderJson.ParseObject(r.Body);
        var uuid = ProviderJson.Str((j?["account"] as JsonObject)?["uuid"]);
        if (uuid == null) throw ProviderException.Invalid();
        var org = j?["organization"] as JsonObject;
        return new ClaudeAccountProfile(uuid, ProviderJson.Str(org?["uuid"]), ProviderJson.Str(org?["organization_type"]), ProviderJson.Str(org?["rate_limit_tier"]));
    }
}
