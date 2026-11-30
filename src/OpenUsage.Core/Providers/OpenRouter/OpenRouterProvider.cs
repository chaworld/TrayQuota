using OpenUsage.Core.Models;

namespace OpenUsage.Core.Providers.OpenRouter;

// STUB: replaced by the port of _upstream/Sources/OpenUsage/Providers/OpenRouter/.
public sealed class OpenRouterProvider : IUsageProvider
{
    public ProviderKind Kind => ProviderKind.OpenRouter;
    public IReadOnlyList<MetricDescriptor> Descriptors(Account account) => [];
    public Task<ProviderSnapshot> ReadAsync(ProviderContext ctx, CancellationToken ct) => throw new NotImplementedException();
}
