using TrayQuota.Core.Models;
using TrayQuota.Core.Net;

namespace TrayQuota.Core.Providers.Devin;

/// Port of _upstream/Sources/OpenUsage/Providers/Devin/ and refreshDevin. The stored session token is read
/// as is (no renewal); a refused one asks to sign in again.
public sealed class DevinProvider : IUsageProvider
{
    public ProviderKind Kind => ProviderKind.Devin;

    public IReadOnlyList<MetricDescriptor> Descriptors(Account account) =>
    [
        new("daily", "Daily quota", "Daily", [new ResourceSpec("daily", ResourceKind.Consumption, "percent")]),
        new("weekly", "Weekly quota", "Weekly", [new ResourceSpec("weekly", ResourceKind.Consumption, "percent")]),
        new("extra", "Extra usage balance", "Extra Usage",
            [new ResourceSpec("extraUsageBalance", ResourceKind.Balance, "usd", ResourceSource.Value, MetricKind.Dollars)]),
    ];

    public async Task<ProviderSnapshot> ReadAsync(ProviderContext ctx, CancellationToken ct)
    {
        var tokens = OAuthHelper.TokensOf(await ctx.CredentialAsync(ct).ConfigureAwait(false));
        var response = await new DevinUsageClient(ctx.Http).FetchUserStatusAsync(tokens, ct).ConfigureAwait(false);
        ProviderException.RequireSuccess(response, ProviderKind.Devin);
        var usage = DevinUsageMapper.Map(response);
        return ctx.Snapshot(usage.Plan, usage.Lines, usage.Notice);
    }
}
