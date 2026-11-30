using OpenUsage.Core.Models;

namespace OpenUsage.Core.Providers.OpenCode;

// STUB: replaced by the port of _upstream/Sources/OpenUsage/Providers/OpenCode/.
public sealed class OpenCodeProvider : IUsageProvider
{
    public ProviderKind Kind => ProviderKind.OpenCode;
    public IReadOnlyList<MetricDescriptor> Descriptors(Account account) => [];
    public Task<ProviderSnapshot> ReadAsync(ProviderContext ctx, CancellationToken ct) => throw new NotImplementedException();
}
