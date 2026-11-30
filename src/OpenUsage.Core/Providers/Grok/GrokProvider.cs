using OpenUsage.Core.Models;
using OpenUsage.Core.Net;

namespace OpenUsage.Core.Providers.Grok;

/// Port of upstream refreshGrok + GrokUsageClient/Mapper.
public sealed class GrokProvider : IUsageProvider
{
    public ProviderKind Kind => ProviderKind.Grok;

    public IReadOnlyList<MetricDescriptor> Descriptors(Account account) =>
    [
        new("weekly", "Weekly limit", "Weekly", [new ResourceSpec("weekly", ResourceKind.Consumption, "percent")]),
        new("payAsYouGo", "Pay as you go", "Extra Usage"),
    ];

    public async Task<ProviderSnapshot> ReadAsync(ProviderContext ctx, CancellationToken ct)
    {
        var credential = await ctx.CredentialAsync(ct).ConfigureAwait(false);
        var client = new GrokUsageClient(ctx.Http);
        var (tokens, usage) = await ctx.OAuth.AuthorizedReadAsync(credential, GrokLogin.RefreshAsync,
            t => client.FetchCreditsConfigAsync(t.AccessToken, ct), ct).ConfigureAwait(false);
        var (lines, notice) = GrokUsageMapper.MapCreditsConfig(usage);

        var planRead = ctx.State.GetOrAdd("grok.plan", () => new HourlyRead<string>());
        var plan = await planRead.GetAsync(ctx.Now(), ctx.Forced, async () =>
        {
            var settings = await client.FetchSettingsAsync(tokens.AccessToken, ct).ConfigureAwait(false);
            return GrokUsageMapper.PlanName(settings) ?? planRead.Value;
        }).ConfigureAwait(false);
        return ctx.Snapshot(plan, lines, notice);
    }
}
