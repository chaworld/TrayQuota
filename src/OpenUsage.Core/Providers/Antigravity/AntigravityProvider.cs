using OpenUsage.Core.Models;

namespace OpenUsage.Core.Providers.Antigravity;

// STUB: replaced by the port of _upstream/Sources/OpenUsage/Providers/Antigravity/.
public sealed class AntigravityProvider : IUsageProvider
{
    public ProviderKind Kind => ProviderKind.Antigravity;
    public IReadOnlyList<MetricDescriptor> Descriptors(Account account) => [];
    public Task<ProviderSnapshot> ReadAsync(ProviderContext ctx, CancellationToken ct) => throw new NotImplementedException();
}
