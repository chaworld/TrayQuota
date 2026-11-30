using System.Text.Json;
using System.Text.Json.Nodes;
using TrayQuota.Core.Models;
using TrayQuota.Core.Net;
using TrayQuota.Core.Providers.Cursor;
using static TrayQuota.Core.Providers.Cursor.PortJson;

namespace TrayQuota.Core.Providers.Devin;

public sealed class DevinUsageClient(IHttp http)
{
    public const string DefaultApiServerUrl = "https://server.codeium.com";
    public const string ApiServerUrlKey = "api_server_url";
    public const string CloudCompatVersion = "1.108.2";

    public Task<HttpResult> FetchUserStatusAsync(OAuthTokens tokens, CancellationToken ct)
    {
        var server = tokens.Extra(ApiServerUrlKey) is { } s && Uri.TryCreate(s, UriKind.Absolute, out _) ? s : DefaultApiServerUrl;
        var body = new Dictionary<string, object>
        {
            ["metadata"] = new Dictionary<string, string>
            {
                ["apiKey"] = tokens.AccessToken,
                ["ideName"] = "devin",
                ["ideVersion"] = CloudCompatVersion,
                ["extensionName"] = "devin",
                ["extensionVersion"] = CloudCompatVersion,
                ["locale"] = "en",
            },
        };
        var url = server.TrimEnd('/') + "/exa.seat_management_pb.SeatManagementService/GetUserStatus";
        return http.SendAsync(new HttpRequestSpec("POST", new Uri(url), new Dictionary<string, string>
        {
            ["Content-Type"] = "application/json",
            ["Connect-Protocol-Version"] = "1",
        }, JsonSerializer.SerializeToUtf8Bytes(body), 15), ct);
    }
}

/// Port of DevinUsageMapper.
public static class DevinUsageMapper
{
    public static MappedUsage Map(HttpResult response)
    {
        if (Obj(Obj(response.Json()), "userStatus") is not { } userStatus) throw ProviderException.Invalid();
        var planStatus = Obj(userStatus, "planStatus") ?? new JsonObject();
        var planInfo = Obj(planStatus, "planInfo") ?? new JsonObject();
        var daily = Quota(planStatus, "dailyQuotaRemainingPercent", "dailyQuotaResetAtUnix");
        var weekly = Quota(planStatus, "weeklyQuotaRemainingPercent", "weeklyQuotaResetAtUnix");

        var lines = new List<MetricLine>();
        if (LooseBool(planInfo["hideDailyQuota"]) == true)
        {
            // A plan that hides its daily quota still meters it. With no weekly window, the Weekly row carries it.
            (double Remaining, DateTimeOffset? ResetsAt)? shown = weekly;
            if (shown == null && daily is { } hidden) shown = (hidden.Remaining, null);
            if (shown is { } s) lines.Add(QuotaLine("Weekly quota", s, WeekMs));
        }
        else
        {
            if (daily is { } d) lines.Add(QuotaLine("Daily quota", d, DayMs));
            if (weekly is { } w) lines.Add(QuotaLine("Weekly quota", w, WeekMs));
        }
        if (Number(planStatus["overageBalanceMicros"]) is { } micros)
            lines.Add(new ValuesLine("Extra usage balance", [new MetricValue(Math.Max(0, micros) / 1_000_000, MetricKind.Dollars)]));
        if (lines.Count == 0) throw ProviderException.Unavailable("Devin reports no quota for this account.");
        var plan = NilIfEmpty(Str(planInfo["planName"])?.Trim());
        return new MappedUsage(plan, lines);
    }

    /// Devin reports the share of a quota left. Proto3 JSON omits a zero, so a window with a reset and no
    /// share has none left. A share present but unreadable is a changed schema, not an empty quota.
    private static (double Remaining, DateTimeOffset? ResetsAt)? Quota(JsonObject planStatus, string key, string resetKey)
    {
        DateTimeOffset? resetsAt = Number(planStatus[resetKey]) is { } secs ? FromEpochSeconds(secs) : null;
        if (planStatus[key] == null) return resetsAt is { } r ? (0, r) : null;
        return Number(planStatus[key]) is { } remaining ? (remaining, resetsAt) : throw ProviderException.Invalid();
    }

    private static ProgressLine QuotaLine(string label, (double Remaining, DateTimeOffset? ResetsAt) quota, long periodMs) =>
        Percent(label, ClampPercent(100 - quota.Remaining), quota.ResetsAt, periodMs);
}
