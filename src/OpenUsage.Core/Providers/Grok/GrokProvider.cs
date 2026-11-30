using OpenUsage.Core.Models;

namespace OpenUsage.Core.Providers.Grok;

// STUB: replaced by the port of _upstream/Sources/OpenUsage/Providers/Grok/.
public sealed class GrokProvider : IUsageProvider
{
    public ProviderKind Kind => ProviderKind.Grok;
    public IReadOnlyList<MetricDescriptor> Descriptors(Account account) => [];
    public Task<ProviderSnapshot> ReadAsync(ProviderContext ctx, CancellationToken ct) => throw new NotImplementedException();
}
