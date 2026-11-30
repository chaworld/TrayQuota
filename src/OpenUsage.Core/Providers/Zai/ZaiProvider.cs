using OpenUsage.Core.Models;

namespace OpenUsage.Core.Providers.Zai;

// STUB: replaced by the port of _upstream/Sources/OpenUsage/Providers/Zai/.
public sealed class ZaiProvider : IUsageProvider
{
    public ProviderKind Kind => ProviderKind.Zai;
    public IReadOnlyList<MetricDescriptor> Descriptors(Account account) => [];
    public Task<ProviderSnapshot> ReadAsync(ProviderContext ctx, CancellationToken ct) => throw new NotImplementedException();
}
