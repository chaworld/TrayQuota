using System.Text.Json.Nodes;
using OpenUsage.Core.Models;
using OpenUsage.Core.Net;
using static OpenUsage.Core.Providers.Cursor.PortJson;

namespace OpenUsage.Core.Providers.Cursor;

/// Port of _upstream/Sources/OpenUsage/Providers/Cursor/ (refreshCursor, cursorUsage, descriptors).
public sealed class CursorProvider : IUsageProvider
{
    private const int HistoryDays = 30;
    private static readonly string[] HistoryLabels = ["Today", "Yesterday", "Last 30 Days"];

    public ProviderKind Kind => ProviderKind.Cursor;

    public IReadOnlyList<MetricDescriptor> Descriptors(Account account) =>
    [
        Row("usage", "Total usage", "Total Usage", new ResourceSpec("totalUsage", ResourceKind.Consumption, "percent")),
        Row("auto", "Cursor Models", "Cursor Models", new ResourceSpec("autoUsage", ResourceKind.Consumption, "percent")),
        Row("api", "Other Models", "Other Models", new ResourceSpec("apiUsage", ResourceKind.Consumption, "percent")),
        Row("onDemand", "On-demand", "Extra Usage",
            new ResourceSpec("onDemand", ResourceKind.Consumption, "usd", ResourceSource.ProgressOrValue, MetricKind.Dollars)),
        Row("grokBot", "Grok Bot usage", "Grok Bot", new ResourceSpec("grokBot", ResourceKind.Consumption, "percent")),
        Row("requests", "Requests", "Requests", new ResourceSpec("requests", ResourceKind.Consumption, "requests")),
        Row("credits", "Credits", "Credits",
            new ResourceSpec("credits", ResourceKind.Balance, "usd", ResourceSource.Value, MetricKind.Dollars)),
        new MetricDescriptor("today", "Today", "Today", IsTimeRange: true, UnreportedKind: MetricKind.Dollars),
        new MetricDescriptor("yesterday", "Yesterday", "Yesterday", IsTimeRange: true, UnreportedKind: MetricKind.Dollars),
        new MetricDescriptor("last30", "Last 30 Days", "Last 30 Days", IsTimeRange: true, UnreportedKind: MetricKind.Dollars),
    ];

    private static MetricDescriptor Row(string key, string label, string title, ResourceSpec resource) =>
        new(key, label, title, [resource]);

    public async Task<ProviderSnapshot> ReadAsync(ProviderContext ctx, CancellationToken ct)
    {
        var credential = await ctx.CredentialAsync(ct).ConfigureAwait(false);
        var tokens = await CursorAuth.TokensAsync(ctx, credential, ct).ConfigureAwait(false);
        var client = new CursorUsageClient(ctx.Http);
        var usageResponse = await client.FetchUsageAsync(tokens.AccessToken, ct).ConfigureAwait(false);
        if (ProviderException.IsAuthFailure(usageResponse))
        {
            tokens = await ctx.OAuth.RenewAsync(tokens, CursorAuth.Grant, ct).ConfigureAwait(false);
            usageResponse = await client.FetchUsageAsync(tokens.AccessToken, ct).ConfigureAwait(false);
        }
        ProviderException.RequireSuccess(usageResponse, ProviderKind.Cursor);
        var usage = ParseObject(usageResponse) ?? throw ProviderException.Invalid();
        var (mapped, history) = await UsageAsync(ctx, usage, client, tokens.AccessToken, ct).ConfigureAwait(false);
        var lines = mapped.Lines;
        lines.AddRange(HistoryLines(ctx.Now(), history));
        return ctx.Snapshot(mapped.Plan, lines, mapped.Notice);
    }

    private async Task<(MappedUsage Usage, IReadOnlyDictionary<DateOnly, CursorTotals>? History)> UsageAsync(
        ProviderContext ctx, JsonObject usage, CursorUsageClient client, string token, CancellationToken ct)
    {
        var now = ctx.Now();
        var historyTask = RefreshHistoryAsync(ctx, client, token, ct);
        JsonObject? summary = null;
        var summaryRead = false;
        async Task<JsonObject?> ReadSummary()
        {
            if (!summaryRead)
            {
                summaryRead = true;
                summary = await OptionalJson(ctx, "usage-summary", () => client.FetchUsageSummaryAsync(token, ct)).ConfigureAwait(false);
            }
            return summary;
        }

        var planRead = ctx.State.GetOrAdd("cursor.plan", () => new HourlyRead<string>());
        var mergedRead = ctx.State.GetOrAdd("cursor.merged", () => new HourlyRead<string>());
        var membershipRead = ctx.State.GetOrAdd("cursor.membership", () => new HourlyRead<string>());
        if (planRead.IsDue(now, ctx.Forced))
        {
            var plan = await OptionalJson(ctx, "plan", () => Wrap(client.FetchPlanAsync(token, ct))).ConfigureAwait(false);
            var fresh = NilIfEmpty(Str(Obj(plan, "planInfo")?["planName"])?.Trim());
            planRead.Record(fresh ?? planRead.Value, now);
            if (plan != null) mergedRead.Record(Bool(plan["isMerged"]) == true ? "true" : "false", now);
            else mergedRead.Record(mergedRead.Value, now);
        }
        if (membershipRead.IsDue(now, ctx.Forced))
        {
            var membership = CursorUsageMapper.MembershipType(await ReadSummary().ConfigureAwait(false));
            membershipRead.Record(membership ?? membershipRead.Value, now);
        }
        var planName = planRead.Value;
        var isMerged = mergedRead.Value == "true";
        var membershipType = membershipRead.Value;
        var isOrgSeat = membershipType != null && CursorUsageMapper.OrgMembershipTypes.Contains(membershipType);
        var displayPlanName = CursorUsageMapper.ResolvedPlanName(planName, membershipType);
        var facts = new CursorPlanUsageFacts(usage);
        var fallback = CursorUsageMapper.ShouldUseRequestBasedFallback(facts, isOrgSeat ? membershipType : planName);

        MappedUsage mapped;
        if (fallback.ShouldFallback)
        {
            mapped = CursorSummaryMapper.Map(
                await ReadSummary().ConfigureAwait(false),
                await OptionalJson(ctx, "request-based usage", () => client.FetchRequestBasedUsageAsync(token, ct)).ConfigureAwait(false),
                displayPlanName, fallback.Message);
        }
        else if (facts.ShouldTryGenericRequestFallback &&
                 await OptionalJson(ctx, "request-based usage", () => client.FetchRequestBasedUsageAsync(token, ct)).ConfigureAwait(false) is { } requestUsage &&
                 TryMap(() => CursorSummaryMapper.Map(null, requestUsage, displayPlanName, "")) is { } requestBased)
        {
            mapped = requestBased;
        }
        else if (isMerged)
        {
            var balance = await OptionalJson(ctx, "credit balance", () => Wrap(client.FetchComplatCreditBalanceAsync(token, ct))).ConfigureAwait(false);
            var status = await OptionalJson(ctx, "usage status", () => client.FetchUsageStatusAsync(token, ct)).ConfigureAwait(false);
            mapped = CursorUsageMapper.MapUsage(usage, planName, null, 0, new CursorUnifiedBilling(balance, status)) with
            {
                Plan = CursorUsageMapper.ResolvedPlanLabel(planName, membershipType),
            };
        }
        else
        {
            var stripe = await OptionalJson(ctx, "prepaid-balance", () => client.FetchStripeBalanceAsync(token, ct)).ConfigureAwait(false);
            var grants = await OptionalJson(ctx, "credit-grants", () => Wrap(client.FetchCreditsAsync(token, ct))).ConfigureAwait(false);
            mapped = CursorUsageMapper.MapUsage(usage, planName, grants, CursorUsageMapper.StripeBalanceCents(stripe));
            mapped = mapped with { Plan = CursorUsageMapper.ResolvedPlanLabel(planName, membershipType) };
            var needsOnDemand = !mapped.Lines.Any(l => l.Label == "On-demand");
            if ((isOrgSeat ? needsOnDemand : facts.IsTeamByShape) &&
                await ReadSummary().ConfigureAwait(false) is { } s && CursorSummaryMapper.HasUsableSummaryPayload(s))
            {
                CursorSummaryMapper.AppendMissingOnDemand(s, mapped.Lines);
                mapped = mapped with
                {
                    Plan = CursorUsageMapper.ResolvedPlanLabel(planName, CursorUsageMapper.MembershipType(s) ?? membershipType) ?? mapped.Plan,
                };
            }
        }

        if (!isMerged &&
            await OptionalJson(ctx, "Grok Bot usage", () => Wrap(client.FetchGrokBotUsageAsync(token, ct))).ConfigureAwait(false) is { } grokBot &&
            CursorUsageMapper.MapGrokBotUsage(grokBot) is { } grokLine)
            mapped.Lines.Add(grokLine);
        return (mapped, await historyTask.ConfigureAwait(false));
    }

    private static async Task<HttpResult?> Wrap(Task<HttpResult> t) => await t.ConfigureAwait(false);

    private static MappedUsage? TryMap(Func<MappedUsage> map)
    {
        try { return map(); }
        catch (ProviderException) { return null; }
    }

    /// A secondary read: any failure, non-2xx answer or non-object body is just a missing answer.
    private static async Task<JsonObject?> OptionalJson(ProviderContext ctx, string label, Func<Task<HttpResult?>> request)
    {
        HttpResult? response;
        try { response = await request().ConfigureAwait(false); }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            AppLog.Warn($"{ctx.Account.CardId} optional {label} request failed: {e.Message}");
            return null;
        }
        if (response == null)
        {
            AppLog.Warn($"{ctx.Account.CardId} optional {label} request could not be prepared from the current session");
            return null;
        }
        if (!response.IsSuccess)
        {
            AppLog.Warn($"{ctx.Account.CardId} optional {label} request returned HTTP {response.Status}");
            return null;
        }
        var body = ParseObject(response);
        if (body == null) AppLog.Warn($"{ctx.Account.CardId} optional {label} response was not a JSON object");
        return body;
    }

    /// Reads the due days and returns every read day. Never throws on a provider failure, so history cannot
    /// fail the card.
    private static async Task<IReadOnlyDictionary<DateOnly, CursorTotals>?> RefreshHistoryAsync(
        ProviderContext ctx, CursorUsageClient client, string token, CancellationToken ct)
    {
        var ledger = ctx.State.GetOrAdd("cursor.ledger", () => new CursorUsageLedger());
        var asOf = ctx.Now();
        var span = CursorHistorySource.DayStarts(HistoryDays, asOf, TimeZoneInfo.Local);
        var due = ledger.Due(span);
        if (ledger.IsHeld(asOf))
            ledger.Record(new Dictionary<DateOnly, CursorTotals>(), due, span);
        else
        {
            var source = new CursorHistorySource(client, token, ctx.Account.CardId);
            var read = await source.ReadAsync(due, asOf, ct).ConfigureAwait(false);
            ledger.Record(read.Days, due, span);
            if (read.RateLimitedFor is { } wait) ledger.Hold(wait, ctx.Now());
        }
        return ledger.Days;
    }

    /// Today, Yesterday and Last 30 Days: the sum of the days that were read; a window with none read has no row.
    /// Each row is the spend, then the tokens.
    private static IEnumerable<MetricLine> HistoryLines(DateTimeOffset now, IReadOnlyDictionary<DateOnly, CursorTotals>? days)
    {
        if (days == null) yield break;
        var span = CursorHistorySource.DayStarts(HistoryDays, now, TimeZoneInfo.Local);
        var windows = new[] { (HistoryLabels[0], 0, 0), (HistoryLabels[1], 1, 1), (HistoryLabels[2], 0, HistoryDays - 1) };
        foreach (var (label, from, to) in windows)
        {
            var read = Enumerable.Range(from, to - from + 1).Select(i => span[i]).Where(days.ContainsKey).Select(d => days[d]).ToList();
            if (read.Count == 0) continue;
            var total = read.Aggregate((a, b) => a.Plus(b));
            yield return new ValuesLine(label, [
                new MetricValue(total.Spend, MetricKind.Dollars),
                new MetricValue(total.Tokens, MetricKind.Count, "tokens"),
            ]);
        }
    }
}
