using OpenUsage.Core.Models;

namespace OpenUsage.Core.Providers.Amp;

// STUB: replaced by the port of _upstream/Sources/OpenUsage/Providers/Amp/.
public sealed class AmpProvider : IUsageProvider
{
    public ProviderKind Kind => ProviderKind.Amp;
    public IReadOnlyList<MetricDescriptor> Descriptors(Account account) => [];
    public Task<ProviderSnapshot> ReadAsync(ProviderContext ctx, CancellationToken ct) => throw new NotImplementedException();
}
