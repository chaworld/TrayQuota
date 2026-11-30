using System.Text.Json.Nodes;
using OpenUsage.Core.Models;
using OpenUsage.Core.Net;
using OpenUsage.Core.Providers.Claude;

namespace OpenUsage.Core.Providers.Codex;

/// Port of _upstream Providers/Codex (refreshCodex: usage, hourly reset credits, analytics history).
public sealed class CodexProvider : IUsageProvider
{
    public ProviderKind Kind => ProviderKind.Codex;

    private static MetricDescriptor History(string key, string label) =>
        new(key, label, label, IsTimeRange: true, UnreportedKind: MetricKind.Count);

    private static readonly IReadOnlyList<MetricDescriptor> DescriptorList =
    [
        MetricDescriptor.Limit("session", "Session"),
        MetricDescriptor.Limit("weekly", "Weekly"),
        MetricDescriptor.Limit("spark", "Spark"),
        MetricDescriptor.Limit("sparkWeekly", "Spark Weekly"),
        new("credits", "Credits", "Extra Usage",
            [new ResourceSpec("credits", ResourceKind.Balance, "credits", ResourceSource.Value, MetricKind.Count, "credits")]),
        new("creditLimit", "Credit Limit", "Credit Limit"),
        new("rateLimitResets", "Rate Limit Resets", "Limit Resets",
            [new ResourceSpec("rateLimitResets", ResourceKind.Balance, "resets", ResourceSource.Value, MetricKind.Count, "available")],
            IsResetCount: true),
        History("today", "Today"),
        History("yesterday", "Yesterday"),
        History("last30", "Last 30 Days"),
    ];

    public IReadOnlyList<MetricDescriptor> Descriptors(Account account) => DescriptorList;

    public async Task<ProviderSnapshot> ReadAsync(ProviderContext ctx, CancellationToken ct)
    {
        var credential = await ctx.CredentialAsync(ct).ConfigureAwait(false);
        var client = new CodexUsageClient(ctx.Http);
        var (tokens, response) = await ctx.OAuth.AuthorizedReadAsync(credential,
            (refresh, http, now, token) => CodexLogin.RefreshAsync(refresh, http, now, token),
            t => client.FetchUsageAsync(t.AccessToken, t.Extra("chatgpt_account_id"), ct), ct).ConfigureAwait(false);
        var accountId = tokens.Extra("chatgpt_account_id");

        // The dedicated reset-credit list (with expiries) is read once an hour, and only behind a good usage read.
        JsonObject? resetCredits = null;
        if (response.IsSuccess)
        {
            var read = ctx.State.GetOrAdd("codex.resetCredits", () => new HourlyRead<JsonObject>());
            resetCredits = await read.GetAsync(ctx.Now(), ctx.Forced, async () =>
            {
                var r = await client.FetchResetCreditsAsync(tokens.AccessToken, accountId, ct).ConfigureAwait(false);
                return r.IsSuccess ? ProviderJson.ParseObject(r.Body) : null;
            }).ConfigureAwait(false);
        }

        var (plan, lines) = CodexUsageMapper.Map(response, resetCredits, ctx.Now());

        var ledger = ctx.State.GetOrAdd("codex.ledger", () => new CodexLedger());
        await ledger.RefreshAsync(client, tokens.AccessToken, accountId, ctx.Now(), ctx.Forced, ct).ConfigureAwait(false);
        foreach (var (label, first, last) in new[] { ("Today", 0, 0), ("Yesterday", 1, 1), ("Last 30 Days", 0, CodexLedger.SpanDays - 1) })
            if (ledger.Line(label, ctx.Now(), first, last) is { } line) lines.Add(line);

        return ctx.Snapshot(plan, lines);
    }
}
