using TrayQuota.Core.Models;
using TrayQuota.Core.Net;
using TrayQuota.Core.Providers.Grok;

namespace TrayQuota.Core.Providers.Ollama;

/// Port of upstream refreshOllama + OllamaUsageMapper + OllamaHistorySource.
public sealed class OllamaProvider : IUsageProvider
{
    private static readonly HistoryRow Today = HistoryRow.For(UsageWindow.Today, UsageMeasure.UsageValue, UsageMeasure.Tokens);
    private static readonly HistoryRow Yesterday = HistoryRow.For(UsageWindow.Yesterday, UsageMeasure.UsageValue, UsageMeasure.Tokens);
    private static readonly HistoryRow Last30 = HistoryRow.For(UsageWindow.LastDays(30), UsageMeasure.UsageValue, UsageMeasure.Tokens);
    private static readonly HistoryRow Requests = HistoryRow.Over("Requests", UsageMeasure.Requests, UsageWindow.LastDays(30));
    /// History rows, in descriptor order, with the descriptor keys.
    private static readonly (string Key, HistoryRow Row)[] Rows =
        [("today", Today), ("yesterday", Yesterday), ("last30", Last30), ("requests", Requests)];

    public ProviderKind Kind => ProviderKind.Ollama;

    public IReadOnlyList<MetricDescriptor> Descriptors(Account account) =>
    [
        MetricDescriptor.Limit("session", "Session"),
        MetricDescriptor.Limit("weekly", "Weekly"),
        MetricDescriptor.Limit("monthly", "Monthly"),
        new("purchasedCredits", "Purchased Credits", "Extra Usage",
            [new ResourceSpec("purchasedCredits", ResourceKind.Balance, "usd", ResourceSource.Value, MetricKind.Dollars)]),
        .. Rows.Select(r => r.Row.Descriptor(r.Key)),
    ];

    public async Task<ProviderSnapshot> ReadAsync(ProviderContext ctx, CancellationToken ct)
    {
        if (await ctx.CredentialAsync(ct).ConfigureAwait(false) is not ApiKeyCredential { Key: var key }) throw ProviderException.Invalid();
        var client = new OllamaUsageClient(ctx.Http);
        var balance = await client.FetchBalanceAsync(key, ct).ConfigureAwait(false);
        ProviderException.RequireSuccess(balance, ProviderKind.Ollama, AuthMethod.ApiKey);

        var accountRead = ctx.State.GetOrAdd("ollama.account", () => new HourlyRead<HttpResult>());
        var account = await accountRead.GetAsync(ctx.Now(), ctx.Forced, async () =>
        {
            var r = await client.FetchAccountAsync(key, ct).ConfigureAwait(false);
            return r.IsSuccess ? r : accountRead.Value;
        }).ConfigureAwait(false);

        var lines = OllamaUsageMapper.BalanceLines(balance);
        var ledger = ctx.State.GetOrAdd("ollama.ledger", () => new UsageLedger());
        var source = new OllamaHistorySource(client, key, ctx.Account.CardId);
        var history = await ledger.RefreshAsync(ctx.Now(), 30, TimeSpan.FromHours(1), ctx.Forced,
            due => source.ReadAsync(due, ctx.Now(), ct)).ConfigureAwait(false);
        lines.AddRange(Rows.Select(r => r.Row.Line(history)).OfType<MetricLine>());
        return ctx.Snapshot(OllamaUsageMapper.Plan(account), lines);
    }
}
