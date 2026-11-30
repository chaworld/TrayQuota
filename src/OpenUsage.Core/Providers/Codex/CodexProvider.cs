using OpenUsage.Core.Models;

namespace OpenUsage.Core.Providers.Codex;

// STUB: replaced by the port of _upstream/Sources/OpenUsage/Providers/Codex/.
public sealed class CodexProvider : IUsageProvider
{
    public ProviderKind Kind => ProviderKind.Codex;
    public IReadOnlyList<MetricDescriptor> Descriptors(Account account) => [];
    public Task<ProviderSnapshot> ReadAsync(ProviderContext ctx, CancellationToken ct) => throw new NotImplementedException();
}
