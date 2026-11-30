using TrayQuota.Core.Models;
using TrayQuota.Core.Net;
using TrayQuota.Core.Providers.Claude;

namespace TrayQuota.Core.Providers.Antigravity;

/// Port of _upstream Providers/Antigravity (refreshAntigravity: renew once on a 401, then the quota summary).
public sealed class AntigravityProvider : IUsageProvider
{
    public ProviderKind Kind => ProviderKind.Antigravity;

    private static readonly IReadOnlyList<MetricDescriptor> DescriptorList =
    [
        new("geminiPro", AntigravityUsageMapper.SessionLabel, "Gemini 5h", [new ResourceSpec("geminiSession", ResourceKind.Consumption, "percent")]),
        new("geminiWeekly", AntigravityUsageMapper.WeeklyLabel, "Gemini", [new ResourceSpec("geminiWeekly", ResourceKind.Consumption, "percent")]),
        new("argonWeekly", AntigravityUsageMapper.ArgonWeeklyLabel, "Argon", [new ResourceSpec("argonWeekly", ResourceKind.Consumption, "percent")]),
        new("claude", AntigravityUsageMapper.ClaudeLabel, "Claude 5h", [new ResourceSpec("nonGeminiSession", ResourceKind.Consumption, "percent")]),
        new("claudeWeekly", AntigravityUsageMapper.ClaudeWeeklyLabel, "Claude", [new ResourceSpec("nonGeminiWeekly", ResourceKind.Consumption, "percent")]),
    ];

    public IReadOnlyList<MetricDescriptor> Descriptors(Account account) => DescriptorList;

    public async Task<ProviderSnapshot> ReadAsync(ProviderContext ctx, CancellationToken ct)
    {
        var credential = await ctx.CredentialAsync(ct).ConfigureAwait(false);
        RefreshGrant grant = (refresh, http, now, token) => AntigravityLogin.RefreshAsync(refresh, http, now, token);
        var tokens = await ctx.OAuth.FreshTokensAsync(credential, grant, ct).ConfigureAwait(false);
        try
        {
            return await UsageAsync(ctx, tokens.AccessToken, ct).ConfigureAwait(false);
        }
        catch (TokenRefusedException)
        {
            AppLog.Debug($"{ctx.Account.CardId} usage read unauthorized; renewing the sign-in once");
            var renewed = await ctx.OAuth.RenewAsync(tokens, grant, ct).ConfigureAwait(false);
            try { return await UsageAsync(ctx, renewed.AccessToken, ct).ConfigureAwait(false); }
            catch (TokenRefusedException) { throw ProviderException.SignInExpired(ProviderKind.Antigravity); }
        }
    }

    private static async Task<ProviderSnapshot> UsageAsync(ProviderContext ctx, string token, CancellationToken ct)
    {
        var client = new AntigravityUsageClient(ctx.Http);
        // The plan body is read once an hour; a failed read stays due for the next pass.
        var planRead = ctx.State.GetOrAdd("antigravity.codeAssist", () => new HourlyRead<byte[]>());
        if (planRead.IsDue(ctx.Now(), ctx.Forced))
        {
            try { planRead.Record(await client.LoadCodeAssistAsync(token, ct).ConfigureAwait(false), ctx.Now()); }
            catch (ProviderException e) { AppLog.Debug($"{ctx.Account.CardId} plan lookup failed: {e.Message}"); }
        }
        var codeAssist = planRead.Value;
        var bodies = await client.QuotaSummaryAsync(token, codeAssist == null ? null : AntigravityUsageMapper.ParseProject(codeAssist), ct).ConfigureAwait(false);
        var lines = AntigravityUsageMapper.ParseQuotaSummaries(bodies) ?? throw ProviderException.Invalid();
        return ctx.Snapshot(codeAssist == null ? null : AntigravityUsageMapper.ParsePlan(codeAssist), lines);
    }
}
