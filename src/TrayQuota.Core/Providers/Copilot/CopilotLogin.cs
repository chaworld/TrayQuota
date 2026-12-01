using System.Text;
using System.Text.Json.Nodes;
using TrayQuota.Core.Models;
using TrayQuota.Core.Net;
using TrayQuota.Core.Providers.Amp;
using TrayQuota.Core.Providers.Cursor;

namespace TrayQuota.Core.Providers.Copilot;

/// GitHub's device sign-in for Copilot. It first asks for a GHE.com domain (blank is github.com, a bare name
/// gets .ghe.com). An enterprise sign-in also reads usage once so an account without a Copilot seat is never
/// added. (Port of upstream CopilotLogin.)
public sealed class CopilotLogin(IHttp http) : IProviderLogin
{
    public static readonly string ClientId = Encoding.UTF8.GetString(Convert.FromBase64String("SXYxLmI1MDdhMDhjODdlY2ZlOTg="));
    /// The scope Copilot's own sign-in asks for, known to read /copilot_internal/user.
    public const string Scopes = "read:user";
    private readonly IHttp _http = http;

    public async Task<LoginResult> LoginAsync(ILoginUi ui, CancellationToken ct)
    {
        var domain = await AskDomainAsync(ui, ct).ConfigureAwait(false);
        try
        {
            return await SignInAsync(domain, ui, ct).ConfigureAwait(false);
        }
        catch (ProviderException e) when (domain.Enterprise != null && e.Kind is ProviderErrorKind.Offline or ProviderErrorKind.Unreachable)
        {
            AppLog.Warn($"could not reach {domain.Host}: {e.Kind}");
            throw ProviderException.Unavailable($"Couldn’t reach {domain.Host}. Check the address and your connection.");
        }
    }

    /// Asks until the address is a GHE.com domain or github.com; null (cancelled) ends the sign-in.
    private static async Task<GitHubDomain> AskDomainAsync(ILoginUi ui, CancellationToken ct)
    {
        var hint = "Leave blank for github.com, or enter your GitHub Enterprise Cloud domain like octocorp.ghe.com";
        while (true)
        {
            var typed = await ui.AskTextAsync("GitHub Domain", hint, false, ct).ConfigureAwait(false) ?? throw LoginException.Cancelled();
            if (GitHubDomain.Parse(typed) is { } domain) return domain;
            hint = GitHubDomain.InvalidMessage;
        }
    }

    private async Task<LoginResult> SignInAsync(GitHubDomain domain, ILoginUi ui, CancellationToken ct)
    {
        var token = await DeviceAuthorization.RunAsync(
            "GitHub", domain.WebUrl("/login/device/code").ToString(), domain.WebUrl("/login/oauth/access_token").ToString(),
            ClientId, Scopes, "GitHub device sign-in was denied.", _http, ui, ct,
            headers: new Dictionary<string, string> { ["User-Agent"] = "TrayQuota" },
            // A GHE.com tenant may still send its users to github.com to enter the code.
            extraSites: ["github.com"]).ConfigureAwait(false);

        var profile = await _http.SendAsync(new HttpRequestSpec("GET", domain.ApiUrl("/user"), new Dictionary<string, string>
        {
            ["Authorization"] = "Bearer " + token.AccessToken,
            ["Accept"] = "application/vnd.github+json",
            ["User-Agent"] = "TrayQuota",
            ["X-GitHub-Api-Version"] = "2022-11-28",
        }), ct).ConfigureAwait(false);
        if (!profile.IsSuccess) throw LoginException.Failed(profile.Status);
        var user = profile.Json() as JsonObject ?? throw LoginException.Invalid();
        var login = PortJson.Str(user["login"]) ?? throw LoginException.Invalid();
        var userId = PortJson.Number(user["id"]) is { } id ? ((long)id).ToString() : login;
        var identity = $"github:{userId}";
        if (domain.Enterprise is { } host)
        {
            await RequireSeatAsync(token.AccessToken, login, domain, ct).ConfigureAwait(false);
            // The same user id on two domains is two accounts.
            identity = $"github:{host}:{userId}";
        }
        var tokens = new OAuthTokens(token.AccessToken, Extras: new Dictionary<string, string> { [OAuthTokens.IdentityKey] = identity });
        return new LoginResult(login, new OAuthCredential(tokens), Domain: domain.Saved);
    }

    private async Task<bool> RequireSeatAsync(string token, string login, GitHubDomain domain, CancellationToken ct)
    {
        var usage = await new CopilotUsageClient(_http).FetchUsageAsync(token, domain, ct).ConfigureAwait(false);
        if (usage.IsSuccess) return true;
        AppLog.Warn($"copilot seat check on {domain.Host} failed with HTTP {usage.Status}");
        if (ProviderException.IsAuthFailure(usage) || usage.Status == 404)
            throw ProviderException.Unavailable($"{login} has no Copilot seat on {domain.Host}. Ask your GitHub admin for one, then try again.");
        if (ProviderException.IsRateLimit(usage)) throw ProviderException.RateLimited(ProviderException.RetryAfterOf(usage));
        throw ProviderException.Failed(usage.Status);
    }
}
