using OpenUsage.Core.Models;

namespace OpenUsage.Core.Providers.Cursor;

// STUB: replaced by the port of _upstream/Sources/OpenUsage/Providers/Cursor/.
public sealed class CursorProvider : IUsageProvider
{
    public ProviderKind Kind => ProviderKind.Cursor;
    public IReadOnlyList<MetricDescriptor> Descriptors(Account account) => [];
    public Task<ProviderSnapshot> ReadAsync(ProviderContext ctx, CancellationToken ct) => throw new NotImplementedException();
}
