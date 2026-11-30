using OpenUsage.Core.Models;
using OpenUsage.Core.Net;
using OpenUsage.Core.Providers.Grok;

namespace OpenUsage.Core.Providers.Zai;

/// Port of upstream refreshZAI + ZAIUsageMapper + the Limit Resets row (shown only; never spent).
public sealed class ZaiProvider : IUsageProvider
{
    public ProviderKind Kind => ProviderKind.Zai;

    public IReadOnlyList<MetricDescriptor> Descriptors(Account account) =>
    [
        MetricDescriptor.Limit("session", "Session"),
        MetricDescriptor.Limit("weekly", "Weekly"),
        MetricDescriptor.Limit("webSearches", "Web Searches", "searches"),
        new("rateLimitResets", "Rate Limit Resets", "Limit Resets",
            [new ResourceSpec("rateLimitResets", ResourceKind.Balance, "resets", ResourceSource.Value, MetricKind.Count, "available")],
            IsResetCount: true),
    ];

    public async Task<ProviderSnapshot> ReadAsync(ProviderContext ctx, CancellationToken ct)
    {
        if (await ctx.CredentialAsync(ct).ConfigureAwait(false) is not ApiKeyCredential { Key: var key }) throw ProviderException.Invalid();
        var client = new ZaiUsageClient(ctx.Http);
        var quota = await client.FetchQuotaAsync(key, ct).ConfigureAwait(false);
        ProviderException.RequireSuccess(quota, ProviderKind.Zai, AuthMethod.ApiKey);

        var subscriptionRead = ctx.State.GetOrAdd("zai.subscription", () => new HourlyRead<HttpResult>());
        var subscription = await subscriptionRead.GetAsync(ctx.Now(), ctx.Forced, async () =>
        {
            var r = await client.FetchSubscriptionAsync(key, ct).ConfigureAwait(false);
            return r.IsSuccess ? r : subscriptionRead.Value;
        }).ConfigureAwait(false);

        var lines = ZaiUsageMapper.MapQuota(quota);

        // The banked resets are read at most once an hour; a failure only costs the Limit Resets row.
        var resetsRead = ctx.State.GetOrAdd("zai.resets", () => new HourlyRead<List<ZaiReset>>());
        var resets = await resetsRead.GetAsync(ctx.Now(), ctx.Forced, async () =>
        {
            var r = await client.FetchResetsAsync(key, ct).ConfigureAwait(false);
            ProviderException.RequireSuccess(r, ProviderKind.Zai, AuthMethod.ApiKey);
            return ZaiResets.Resets(r, ctx.Now());
        }).ConfigureAwait(false);
        if (resets != null)
            lines.Add(ZaiResets.Line(resets.Where(x => x.ExpiresAt > ctx.Now()).ToList()));
        return ctx.Snapshot(ZaiUsageMapper.PlanName(subscription), lines);
    }
}
