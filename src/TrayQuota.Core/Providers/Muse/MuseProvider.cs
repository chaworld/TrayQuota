using TrayQuota.Core.Models;
using TrayQuota.Core.Net;
using TrayQuota.Core.Providers.Grok;

namespace TrayQuota.Core.Providers.Muse;

/// Port of upstream refreshMuse + MuseUsageMapper.
public sealed class MuseProvider : IUsageProvider
{
    public ProviderKind Kind => ProviderKind.Muse;

    public IReadOnlyList<MetricDescriptor> Descriptors(Account account) =>
    [
        MetricDescriptor.Limit("session", "Session"),
        MetricDescriptor.Limit("weekly", "Weekly"),
    ];

    public async Task<ProviderSnapshot> ReadAsync(ProviderContext ctx, CancellationToken ct)
    {
        var tokens = OAuthHelper.TokensOf(await ctx.CredentialAsync(ct).ConfigureAwait(false));
        var account = await new MuseUsageClient(ctx.Http).AccountAsync(tokens.AccessToken, ct).ConfigureAwait(false);
        var lines = Map(account, ctx.LastSnapshot?.Lines ?? [], ctx.Now());
        return ctx.Snapshot(account.Plan, lines);
    }

    /// Muse leaves out `subs_usage` until the plan's first use and while the 5-hour window is idle, even when
    /// the week has usage, so the card keeps its last known values then. A kept window whose reset has passed,
    /// and a window Muse has never reported, read 0%.
    internal static List<MetricLine> Map(MuseAccount account, IReadOnlyList<MetricLine> lastKnown, DateTimeOffset now)
    {
        if (!account.IsSubscribed) throw ProviderException.Unavailable("No Muse Code subscription on this account.");
        (string Label, MuseWindow? Window, long PeriodMs)[] windows =
        [
            ("Session", account.Usage?.Window, ParseKit.SessionMs),
            ("Weekly", account.Usage?.Weekly, ParseKit.WeekMs),
        ];
        var lines = new List<MetricLine>();
        foreach (var (label, window, periodMs) in windows)
        {
            if (window != null)
                lines.Add(new ProgressLine(label, window.UsedPercent, 100, ProgressFormat.Percent, window.ResetsAt, periodMs));
            else if (account.Usage == null && lastKnown.FirstOrDefault(l => l.Label == label) is { } kept)
                lines.Add(Aged(kept, now));
            else
                lines.Add(new ProgressLine(label, 0, 100, ProgressFormat.Percent, null, periodMs));
        }
        return lines;
    }

    private static MetricLine Aged(MetricLine line, DateTimeOffset now) =>
        line is ProgressLine { ResetsAt: { } reset } p && reset <= now
            ? new ProgressLine(p.Label, 0, 100, ProgressFormat.Percent, null, p.PeriodDurationMs)
            : line;
}
