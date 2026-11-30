using OpenUsage.Core.Models;

namespace OpenUsage.Core.Providers.Devin;

// STUB: replaced by the port of _upstream/Sources/OpenUsage/Providers/Devin/.
public sealed class DevinProvider : IUsageProvider
{
    public ProviderKind Kind => ProviderKind.Devin;
    public IReadOnlyList<MetricDescriptor> Descriptors(Account account) => [];
    public Task<ProviderSnapshot> ReadAsync(ProviderContext ctx, CancellationToken ct) => throw new NotImplementedException();
}
