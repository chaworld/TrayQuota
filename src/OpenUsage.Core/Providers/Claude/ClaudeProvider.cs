using OpenUsage.Core.Models;

namespace OpenUsage.Core.Providers.Claude;

// STUB: replaced by the port of _upstream/Sources/OpenUsage/Providers/Claude/.
public sealed class ClaudeProvider : IUsageProvider
{
    public ProviderKind Kind => ProviderKind.Claude;
    public IReadOnlyList<MetricDescriptor> Descriptors(Account account) => [];
    public Task<ProviderSnapshot> ReadAsync(ProviderContext ctx, CancellationToken ct) => throw new NotImplementedException();
}
