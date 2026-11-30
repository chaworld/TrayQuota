using OpenUsage.Core.Models;

namespace OpenUsage.Core.Providers.Muse;

// STUB: replaced by the port of _upstream/Sources/OpenUsage/Providers/Muse/.
public sealed class MuseProvider : IUsageProvider
{
    public ProviderKind Kind => ProviderKind.Muse;
    public IReadOnlyList<MetricDescriptor> Descriptors(Account account) => [];
    public Task<ProviderSnapshot> ReadAsync(ProviderContext ctx, CancellationToken ct) => throw new NotImplementedException();
}
