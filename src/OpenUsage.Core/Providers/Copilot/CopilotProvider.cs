using OpenUsage.Core.Models;
using OpenUsage.Core.Net;

namespace OpenUsage.Core.Providers.Copilot;

/// Port of _upstream/Sources/OpenUsage/Providers/Copilot/ and refreshCopilot. An account with an
/// Organization reads that organization's billing with its token; any other reads the seat's own usage.
public sealed class CopilotProvider : IUsageProvider
{
    public ProviderKind Kind => ProviderKind.Copilot;

    public IReadOnlyList<MetricDescriptor> Descriptors(Account account) => account.Organization != null
        ?
        [
            new("orgCredits", "Org Credits", "Org Credits",
                [new ResourceSpec("orgCredits", ResourceKind.Consumption, "credits", ResourceSource.Value, MetricKind.Count, "credits")]),
            new("orgSpend", "Org Spend", "Org Spend",
                [new ResourceSpec("orgSpend", ResourceKind.Consumption, "usd", ResourceSource.Value, MetricKind.Dollars)]),
        ]
        :
        [
            new("premium", "Credits", "Credits",
                [new ResourceSpec("premiumCredits", ResourceKind.Consumption, "credits", ResourceSource.ProgressOrValue, MetricKind.Count)]),
            new("extra", "Extra Usage", "Extra Usage",
                [new ResourceSpec("extraUsage", ResourceKind.Consumption, "count", ResourceSource.Value, MetricKind.Count)]),
            new("chat", "Chat", "Chat", [new ResourceSpec("chat", ResourceKind.Consumption, "percent")]),
            new("completions", "Completions", "Completions", [new ResourceSpec("completions", ResourceKind.Consumption, "percent")]),
        ];

    public async Task<ProviderSnapshot> ReadAsync(ProviderContext ctx, CancellationToken ct)
    {
        var credential = await ctx.CredentialAsync(ct).ConfigureAwait(false);
        var client = new CopilotUsageClient(ctx.Http);
        if (ctx.Account.Organization is { } organization)
        {
            if (credential is not ApiKeyCredential key) throw ProviderException.Invalid();
            return ctx.Snapshot(null, await client.OrganizationUsageAsync(organization, key.Key, ct).ConfigureAwait(false));
        }
        var tokens = OAuthHelper.TokensOf(credential);
        var response = await client.FetchUsageAsync(tokens.AccessToken, GitHubDomain.FromSaved(ctx.Account.Domain), ct).ConfigureAwait(false);
        ProviderException.RequireSuccess(response, ProviderKind.Copilot);
        var usage = CopilotUsageMapper.Map(response);
        return ctx.Snapshot(usage.Plan, usage.Lines, usage.Notice);
    }
}
