using OpenUsage.Core.Models;

namespace OpenUsage.Core.Providers.Ollama;

// STUB: replaced by the port of _upstream/Sources/OpenUsage/Providers/Ollama/.
public sealed class OllamaProvider : IUsageProvider
{
    public ProviderKind Kind => ProviderKind.Ollama;
    public IReadOnlyList<MetricDescriptor> Descriptors(Account account) => [];
    public Task<ProviderSnapshot> ReadAsync(ProviderContext ctx, CancellationToken ct) => throw new NotImplementedException();
}
