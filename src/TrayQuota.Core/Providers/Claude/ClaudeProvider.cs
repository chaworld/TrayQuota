using TrayQuota.Core.Models;
using TrayQuota.Core.Net;

namespace TrayQuota.Core.Providers.Claude;

/// A Claude login's 429 window, kept in the account's memory. Anthropic budgets its usage endpoint per
/// account and holds a penalty on its side, so nothing is sent to the account inside the window.
/// (Sharing the window between cards on one login and across relaunches is the Engine's job: see LoginIdentity.)
internal sealed class ClaudeRateWindow
{
    public DateTimeOffset? Until;
    public int Strikes;
    public DateTimeOffset? GrantsAskedAt;

    public TimeSpan? Wait(DateTimeOffset now) => Until is { } u && now < u ? u - now : null;

    /// RefreshBackoff.delay(failures): min(300s * 2^(n-1), 3600s).
    public static TimeSpan Delay(int failures) =>
        TimeSpan.FromSeconds(Math.Min(300 * Math.Pow(2, Math.Max(0, failures - 1)), 3600));
}

/// Port of _upstream Providers/Claude (refreshClaude, plan and reset-grants reads).
public sealed class ClaudeProvider : IUsageProvider
{
    public ProviderKind Kind => ProviderKind.Claude;

    /// How old the grants read must be before Ctrl+R reads it again.
    private static readonly TimeSpan ForcedGrantsMinimumAge = TimeSpan.FromMinutes(15);

    private static readonly IReadOnlyList<MetricDescriptor> DescriptorList =
    [
        MetricDescriptor.Limit("session", "Session"),
        MetricDescriptor.Limit("weekly", "Weekly"),
        MetricDescriptor.Limit("sonnet", "Sonnet"),
        MetricDescriptor.Limit("fable", "Fable"),
        new("extra", "Extra usage spent", "Extra Usage",
            [new ResourceSpec("extraUsage", ResourceKind.Consumption, "usd", ResourceSource.ProgressOrValue, MetricKind.Dollars)]),
        new("rateLimitResets", ClaudeResetGrantStatus.LineLabel, "Limit Resets",
            [new ResourceSpec("rateLimitResets", ResourceKind.Balance, "resets", ResourceSource.Value, MetricKind.Count, "available")],
            IsResetCount: true),
    ];

    public IReadOnlyList<MetricDescriptor> Descriptors(Account account) => DescriptorList;

    /// The key the Engine shares a 429 window under: one Anthropic login (account/organization uuid) across
    /// cards, or null while the login's identity isn't known yet (the Engine then keys by card).
    public static string? LoginIdentity(OAuthTokens tokens) => tokens.Extra(OAuthTokens.IdentityKey);

    /// Row titles this reading renames, keyed by line label (Enterprise: "Extra usage spent" reads "Spend").
    public static IReadOnlyDictionary<string, string> LineTitles(string? plan) => ClaudeUsageMapper.LineTitles(plan);

    public async Task<ProviderSnapshot> ReadAsync(ProviderContext ctx, CancellationToken ct)
    {
        var credential = await ctx.CredentialAsync(ct).ConfigureAwait(false);
        var window = ctx.State.GetOrAdd("claude.window", () => new ClaudeRateWindow());
        var planRead = ctx.State.GetOrAdd("claude.plan", () => new HourlyRead<string>());
        var grantsRead = ctx.State.GetOrAdd("claude.resetGrants", () => new HourlyRead<ClaudeResetGrantStatus>());
        var client = new ClaudeUsageClient(ctx.Http);
        var now = ctx.Now();
        if (window.Wait(now) is { } wait) throw ProviderException.RateLimited(wait);

        var (tokens, response) = await ctx.OAuth.AuthorizedReadAsync(credential, ClaudeRefresh(ctx),
            t => Send(ctx, window, () => client.FetchUsageAsync(t.AccessToken, ct)), ct).ConfigureAwait(false);
        var lines = ClaudeUsageMapper.MapUsage(response);

        // The reset grants ride right behind the usage read: once an hour, and on Ctrl+R once the last read is 15 minutes old.
        var grantsDue = ctx.Forced
            ? window.GrantsAskedAt is not { } asked || ctx.Now() - asked >= ForcedGrantsMinimumAge
            : grantsRead.IsDue(ctx.Now(), false);
        if (grantsDue)
        {
            var offline = false;
            window.GrantsAskedAt = ctx.Now();
            await grantsRead.GetAsync(ctx.Now(), true, async () =>
            {
                try
                {
                    return ClaudeUsageMapper.MapResetGrants(await Send(ctx, window, () => client.FetchResetGrantsAsync(tokens.AccessToken, ct)).ConfigureAwait(false));
                }
                catch (ProviderException e) when (e.Kind is ProviderErrorKind.Offline or ProviderErrorKind.Unreachable)
                {
                    offline = true;
                    throw;
                }
            }).ConfigureAwait(false);
            // A read that can't connect before the first answer stays due for the next pass.
            if (offline && !grantsRead.HasValue) { grantsRead.Forget(); window.GrantsAskedAt = null; }
        }

        if (window.Wait(ctx.Now()) == null && planRead.IsDue(ctx.Now(), ctx.Forced))
            await planRead.GetAsync(ctx.Now(), ctx.Forced, () => ReadPlanAsync(ctx, window, client, tokens, ct)).ConfigureAwait(false);

        if (ResetsLine(ctx, grantsRead) is { } resets) lines.Add(resets);
        var plan = planRead.Value ?? ctx.LastSnapshot?.Plan;
        return ctx.Snapshot(plan, lines);
    }

    private static RefreshGrant ClaudeRefresh(ProviderContext ctx) =>
        (refresh, http, now, token) => ClaudeLogin.RefreshAsync(refresh, http, now, token);

    /// Reads the plan from the profile; the first profile read also stores the login identity on a credential that lacks it.
    private static async Task<string?> ReadPlanAsync(ProviderContext ctx, ClaudeRateWindow window, ClaudeUsageClient client, OAuthTokens tokens, CancellationToken ct)
    {
        var response = await Send(ctx, window, () => client.FetchProfileAsync(tokens.AccessToken, ct)).ConfigureAwait(false);
        if (ProviderException.IsAuthFailure(response)) throw ProviderException.SignInExpired(ProviderKind.Claude);
        var profile = ClaudeUsageClient.DecodeProfile(response);
        if (tokens.Extra(OAuthTokens.IdentityKey) == null &&
            await ctx.Credentials.LoadAsync(ct).ConfigureAwait(false) is OAuthCredential stored)
            await ctx.Credentials.SaveAsync(new OAuthCredential(stored.Tokens.WithExtra(OAuthTokens.IdentityKey, profile.Identity)), ct).ConfigureAwait(false);
        return ClaudeUsageMapper.FormatLivePlan(profile);
    }

    /// The Rate Limit Resets row: this launch's last answer, or the saved row until the first answer arrives.
    private static MetricLine? ResetsLine(ProviderContext ctx, HourlyRead<ClaudeResetGrantStatus> grantsRead) =>
        grantsRead.HasValue
            ? grantsRead.Value?.Line(ctx.Now())
            : ctx.LastSnapshot?.Line(ClaudeResetGrantStatus.LineLabel);

    /// One request, never sent inside a 429 window; a 429 opens (or widens) the window.
    private static async Task<HttpResult> Send(ProviderContext ctx, ClaudeRateWindow window, Func<Task<HttpResult>> request)
    {
        var now = ctx.Now();
        if (window.Wait(now) is { } wait) throw ProviderException.RateLimited(wait);
        var response = await request().ConfigureAwait(false);
        if (response.Status == 429)
        {
            window.Strikes++;
            var delay = Max(ProviderException.RetryAfterOf(response, now) ?? TimeSpan.Zero, ClaudeRateWindow.Delay(window.Strikes));
            window.Until = now + delay;
            throw ProviderException.RateLimited(delay);
        }
        if (response.IsSuccess) { window.Until = null; window.Strikes = 0; }
        return response;
    }

    private static TimeSpan Max(TimeSpan a, TimeSpan b) => a > b ? a : b;
}
