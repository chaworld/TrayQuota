using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using TrayQuota.Core.Models;
using TrayQuota.Core.Net;
using TrayQuota.Core.Providers.Cursor;

namespace TrayQuota.Core.Providers.Amp;

/// Amp reports usage only as the text `amp usage` prints, through its internal JSON-RPC API.
public sealed class AmpUsageClient(IHttp http)
{
    public const string BalanceUrl = "https://ampcode.com/api/internal?userDisplayBalanceInfo";

    public Task<HttpResult> FetchBalanceAsync(string accessToken, CancellationToken ct) =>
        http.SendAsync(new HttpRequestSpec("POST", new Uri(BalanceUrl), new Dictionary<string, string>
        {
            ["Authorization"] = "Bearer " + accessToken,
            ["Content-Type"] = "application/json",
            ["Accept"] = "application/json",
        }, Encoding.UTF8.GetBytes("""{"method":"userDisplayBalanceInfo","params":{}}"""), 15), ct);
}

/// Amp's `userDisplayBalanceInfo` answers with the text `amp usage` prints, one line per allowance:
///
///     Signed in as amp@example.com (example)
///     Amp Megawatt Tier: agent usage $19.98 of $20.00 remaining (100%), orb usage 737.6h of 750h a1.small
///       orb hours remaining (98%) - period 2026-11-09 to 2026-12-09, ends in 29 days
///     Amp Free: 61% remaining today (resets daily)
///     Individual credits: $57.45 remaining (set up auto-reload to avoid running out) - https://ampcode.com/settings
///
/// Each row shows only what its line states. The tier's period dates its resets; Amp Free's daily reset has
/// no time in the text, so it has none here. Workspace balances are left out. (Port of AmpUsageMapper.)
public static partial class AmpUsageMapper
{
    [GeneratedRegex(@"Amp (?<plan>[^\n]+?) Tier: agent usage \$(?<left>[0-9.,]+) of \$(?<limit>[0-9.,]+) remaining(?<rest>[^\n]*)")]
    private static partial Regex TierRx();
    [GeneratedRegex(@"orb usage (?<left>[0-9.,]+)h of (?<limit>[0-9.,]+)h")]
    private static partial Regex OrbRx();
    [GeneratedRegex(@"Amp Free: \$(?<left>[0-9.,]+)\s*/\s*\$(?<limit>[0-9.,]+) remaining")]
    private static partial Regex FreeDollarsRx();
    [GeneratedRegex(@"Amp Free: (?<left>[0-9.]+)% remaining")]
    private static partial Regex FreePercentRx();
    [GeneratedRegex(@"Individual credits: \$(?<left>[0-9.,]+) remaining")]
    private static partial Regex CreditsRx();
    [GeneratedRegex(@"Signed in as (?<email>[^\s(]+)")]
    private static partial Regex EmailRx();
    [GeneratedRegex(@"period (?<start>\d{4}-\d{2}-\d{2}) to (?<end>\d{4}-\d{2}-\d{2})")]
    private static partial Regex PeriodRx();

    public static MappedUsage Map(HttpResult response)
    {
        var text = DisplayText(response) ?? throw ProviderException.Invalid();
        string? plan = null;
        var lines = new List<MetricLine>();

        var tier = TierRx().Match(text);
        if (tier.Success && Num(tier.Groups["left"].Value) is { } left && Num(tier.Groups["limit"].Value) is { } limit && limit > 0)
        {
            plan = tier.Groups["plan"].Value;
            var rest = tier.Groups["rest"].Value;
            var period = BillingPeriod(rest);
            long? periodMs = period is { } p ? (long)(p.End - p.Start).TotalMilliseconds : null;
            lines.Add(new ProgressLine("Agent Usage", Math.Round((limit - left) * 100, MidpointRounding.AwayFromZero) / 100, limit,
                ProgressFormat.Dollars, period?.End, periodMs));
            var orb = OrbRx().Match(rest);
            if (orb.Success && Num(orb.Groups["left"].Value) is { } orbLeft && Num(orb.Groups["limit"].Value) is { } orbLimit && orbLimit > 0)
                lines.Add(new ProgressLine("Orb Hours", Math.Round((orbLimit - orbLeft) * 10, MidpointRounding.AwayFromZero) / 10, orbLimit,
                    ProgressFormat.Count("hours"), period?.End, periodMs));
        }

        var freeDollars = FreeDollarsRx().Match(text);
        var freePercent = FreePercentRx().Match(text);
        if (freeDollars.Success && Num(freeDollars.Groups["left"].Value) is { } fl && Num(freeDollars.Groups["limit"].Value) is { } fLimit && fLimit > 0)
            lines.Add(PortJson.Percent("Amp Free", (fLimit - fl) / fLimit * 100, null, PortJson.DayMs));
        else if (freePercent.Success && Num(freePercent.Groups["left"].Value) is { } pl)
            lines.Add(PortJson.Percent("Amp Free", 100 - pl, null, PortJson.DayMs));
        if (plan == null && lines.Any(l => l.Label == "Amp Free")) plan = "Free";

        var credits = CreditsRx().Match(text);
        if (credits.Success && Num(credits.Groups["left"].Value) is { } creditsLeft)
            lines.Add(new ValuesLine("Individual Credits", [new MetricValue(creditsLeft, MetricKind.Dollars)]));

        if (lines.Count == 0) throw ProviderException.Invalid();
        return new MappedUsage(plan, lines);
    }

    /// The address after "Signed in as", which names the account.
    public static string? Email(HttpResult response)
    {
        var m = DisplayText(response) is { } t ? EmailRx().Match(t) : null;
        return m is { Success: true } ? m.Groups["email"].Value : null;
    }

    private static string? DisplayText(HttpResult response)
    {
        var text = PortJson.Str(PortJson.Obj(PortJson.Obj(response.Json()), "result")?["displayText"]);
        return text?.Replace("**", "");
    }

    private static double? Num(string text) =>
        double.TryParse(text.Replace(",", ""), NumberStyles.Float, CultureInfo.InvariantCulture, out var d) ? d : null;

    /// The tier's billing dates are whole days, read as UTC midnights.
    private static (DateTimeOffset Start, DateTimeOffset End)? BillingPeriod(string text)
    {
        var m = PeriodRx().Match(text);
        if (!m.Success) return null;
        var style = DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal;
        if (!DateTimeOffset.TryParseExact(m.Groups["start"].Value, "yyyy-MM-dd", CultureInfo.InvariantCulture, style, out var start) ||
            !DateTimeOffset.TryParseExact(m.Groups["end"].Value, "yyyy-MM-dd", CultureInfo.InvariantCulture, style, out var end) ||
            end <= start) return null;
        return (start, end);
    }
}
