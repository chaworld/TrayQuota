using TrayQuota.Core.Models;
using TrayQuota.Core.Net;

namespace TrayQuota.Core.Providers.Amp;

/// Port of _upstream/Sources/OpenUsage/Providers/Amp/ and refreshAmp.
public sealed class AmpProvider : IUsageProvider
{
    public ProviderKind Kind => ProviderKind.Amp;

    public IReadOnlyList<MetricDescriptor> Descriptors(Account account) =>
    [
        new("agent", "Agent Usage", "Agent Usage", [new ResourceSpec("agentUsage", ResourceKind.Consumption, "usd")]),
        new("orbHours", "Orb Hours", "Orb Hours", [new ResourceSpec("orbHours", ResourceKind.Consumption, "hours")]),
        new("free", "Amp Free", "Amp Free", [new ResourceSpec("free", ResourceKind.Consumption, "percent")]),
        new("credits", "Individual Credits", "Credits",
            [new ResourceSpec("credits", ResourceKind.Balance, "usd", ResourceSource.Value, MetricKind.Dollars)]),
    ];

    /// Amp's access token lasts five minutes, so nearly every read renews it first.
    public async Task<ProviderSnapshot> ReadAsync(ProviderContext ctx, CancellationToken ct)
    {
        var credential = await ctx.CredentialAsync(ct).ConfigureAwait(false);
        var client = new AmpUsageClient(ctx.Http);
        var (_, response) = await ctx.OAuth.AuthorizedReadAsync(
            credential, AmpLogin.Refresh, tokens => client.FetchBalanceAsync(tokens.AccessToken, ct), ct).ConfigureAwait(false);
        ProviderException.RequireSuccess(response, ProviderKind.Amp);
        var usage = AmpUsageMapper.Map(response);
        return ctx.Snapshot(usage.Plan, usage.Lines, usage.Notice);
    }
}
