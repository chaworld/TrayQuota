using TrayQuota.Core.Models;
using TrayQuota.Core.Net;
using TrayQuota.Core.Providers.Grok;

namespace TrayQuota.Core.Providers.OpenRouter;

/// Port of upstream refreshOpenRouter. A Management key shows the whole account (Balance, per-day spend from
/// the activity feed); a standard key shows its own spend, Key Limit, Budget and Free Requests.
public sealed class OpenRouterProvider : IUsageProvider
{
    /// Today 0, yesterday 1, prior 30 days up to 30 back: 31 days.
    private const int HistoryDays = 31;

    private static readonly (string Key, HistoryRow Row)[] Rows =
    [
        ("today", HistoryRow.For(UsageWindow.Today, UsageMeasure.Spend)),
        ("yesterday", HistoryRow.For(UsageWindow.Yesterday, UsageMeasure.Spend)),
        ("week", HistoryRow.For(UsageWindow.ThisWeek, UsageMeasure.Spend)),
        ("month", HistoryRow.For(UsageWindow.ThisMonth, UsageMeasure.Spend)),
        ("prior30", HistoryRow.For(UsageWindow.PriorDays(30), UsageMeasure.Spend)),
    ];

    public ProviderKind Kind => ProviderKind.OpenRouter;

    public IReadOnlyList<MetricDescriptor> Descriptors(Account account) =>
    [
        new("balance", "Balance", "Balance",
            [new ResourceSpec("balance", ResourceKind.Balance, "usd", ResourceSource.Value, MetricKind.Dollars)]),
        .. Rows.Select(r => r.Row.Descriptor(r.Key)),
        new("keyLimit", "Key Limit", "Key Limit", [new ResourceSpec("keyLimit", ResourceKind.Consumption, "usd")]),
        new("budget", "Budget", "Budget"),
        new("freeRequests", "Free Requests", "Free Requests"),
    ];

    public async Task<ProviderSnapshot> ReadAsync(ProviderContext ctx, CancellationToken ct)
    {
        if (await ctx.CredentialAsync(ct).ConfigureAwait(false) is not ApiKeyCredential { Key: var apiKey }) throw ProviderException.Invalid();
        var client = new OpenRouterUsageClient(ctx.Http);
        var key = await client.KeyAsync(apiKey, ctx.Now(), ct).ConfigureAwait(false);

        UsageHistory history;
        var lines = new List<MetricLine>();
        if (!key.IsManagement)
        {
            history = new UsageHistory(ctx.Now()) { Reported = key.StandardSpend! };
        }
        else
        {
            lines.AddRange(await client.CreditsLinesAsync(apiKey, ct).ConfigureAwait(false));
            var spend = await client.ListedKeysSpendAsync(apiKey, ct).ConfigureAwait(false);
            var ledger = ctx.State.GetOrAdd("openrouter.ledger", () => new UsageLedger());
            var source = new OpenRouterActivitySource(client, apiKey, ctx.Account.CardId);
            history = await ledger.RefreshAsync(ctx.Now(), HistoryDays, TimeSpan.FromHours(1), ctx.Forced,
                due => source.ReadAsync(due, ctx.Now(), ct)).ConfigureAwait(false);
            history.Reported = spend;
        }
        lines.AddRange(key.Lines);
        lines.AddRange(Rows.Select(r => r.Row.Line(history)).OfType<MetricLine>());
        return ctx.Snapshot(key.Plan, lines);
    }
}
