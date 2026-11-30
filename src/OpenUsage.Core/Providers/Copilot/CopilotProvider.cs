using OpenUsage.Core.Models;

namespace OpenUsage.Core.Providers.Copilot;

// STUB: replaced by the port of _upstream/Sources/OpenUsage/Providers/Copilot/.
public sealed class CopilotProvider : IUsageProvider
{
    public ProviderKind Kind => ProviderKind.Copilot;
    public IReadOnlyList<MetricDescriptor> Descriptors(Account account) => [];
    public Task<ProviderSnapshot> ReadAsync(ProviderContext ctx, CancellationToken ct) => throw new NotImplementedException();
}
