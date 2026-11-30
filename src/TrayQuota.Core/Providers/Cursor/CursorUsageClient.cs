using System.Text;
using System.Text.Json;
using TrayQuota.Core.Net;

namespace TrayQuota.Core.Providers.Cursor;

public sealed record CursorSession(string UserId, string SessionToken);

/// Cursor's endpoints (port of CursorUsageClient). Calls that need the cursor.com cookie return null when the
/// access token names no user, so nothing is sent from a session that can't be read.
public sealed class CursorUsageClient(IHttp http)
{
    public const string UsageUrl = "https://api2.cursor.sh/aiserver.v1.DashboardService/GetCurrentPeriodUsage";
    public const string GrokBotUsageUrl = "https://api2.cursor.sh/aiserver.v1.DashboardService/GetSandUsageStatus";
    public const string PlanUrl = "https://api2.cursor.sh/aiserver.v1.DashboardService/GetPlanInfo";
    public const string RefreshUrl = "https://api2.cursor.sh/oauth/token";
    public const string CreditsUrl = "https://api2.cursor.sh/aiserver.v1.DashboardService/GetCreditGrantsBalance";
    public const string ComplatCreditBalanceUrl = "https://api2.cursor.sh/aiserver.v1.DashboardService/GetComplatCreditBalance";
    public const string UsageStatusUrl = "https://cursor.com/api/dashboard/v2/usage-status?scope=user";
    public const string RestUsageUrl = "https://cursor.com/api/usage";
    public const string UsageSummaryUrl = "https://cursor.com/api/usage-summary";
    public const string StripeUrl = "https://cursor.com/api/auth/stripe";
    public const string ProfileUrl = "https://cursor.com/api/auth/me";
    public const string UsageEventsUrl = "https://cursor.com/api/dashboard/get-filtered-usage-events";
    public const string ClientId = "KbZUR41cY7W6zRSdpSUJ7I7mLYBKOCmB";

    public Task<HttpResult> RefreshTokenAsync(string refreshToken, CancellationToken ct) =>
        http.SendAsync(HttpRequestSpec.PostJson(RefreshUrl, new Dictionary<string, string>
        {
            ["grant_type"] = "refresh_token",
            ["client_id"] = ClientId,
            ["refresh_token"] = refreshToken,
        }), ct);

    public Task<HttpResult> FetchUsageAsync(string token, CancellationToken ct) => ConnectPost(UsageUrl, token, ct);
    public Task<HttpResult> FetchGrokBotUsageAsync(string token, CancellationToken ct) => ConnectPost(GrokBotUsageUrl, token, ct);
    public Task<HttpResult> FetchPlanAsync(string token, CancellationToken ct) => ConnectPost(PlanUrl, token, ct);
    public Task<HttpResult> FetchCreditsAsync(string token, CancellationToken ct) => ConnectPost(CreditsUrl, token, ct);
    /// The prepaid credit balance of an account whose Cursor, X and Grok plans are merged.
    public Task<HttpResult> FetchComplatCreditBalanceAsync(string token, CancellationToken ct) => ConnectPost(ComplatCreditBalanceUrl, token, ct);

    /// The month's additional usage and its limit, as the dashboard's Additional usage card shows them.
    public Task<HttpResult?> FetchUsageStatusAsync(string token, CancellationToken ct) => SessionGet(UsageStatusUrl, token, ct);
    public Task<HttpResult?> FetchUsageSummaryAsync(string token, CancellationToken ct) => SessionGet(UsageSummaryUrl, token, ct);
    public Task<HttpResult?> FetchStripeBalanceAsync(string token, CancellationToken ct) => SessionGet(StripeUrl, token, ct);
    public Task<HttpResult?> FetchProfileAsync(string token, CancellationToken ct) => SessionGet(ProfileUrl, token, ct);

    public Task<HttpResult?> FetchRequestBasedUsageAsync(string token, CancellationToken ct) =>
        SessionGet(RestUsageUrl + "?user=" + Uri.EscapeDataString(SessionOf(token)?.UserId ?? ""), token, ct);

    /// One page of the usage events between start and end (epoch ms, both inclusive).
    public async Task<HttpResult?> FetchUsageEventsPageAsync(string token, long startMs, long endMs, int page, int pageSize, CancellationToken ct)
    {
        if (SessionOf(token) is not { } session) return null;
        var body = JsonSerializer.SerializeToUtf8Bytes(new Dictionary<string, object>
        {
            ["startDate"] = startMs.ToString(System.Globalization.CultureInfo.InvariantCulture),
            ["endDate"] = endMs.ToString(System.Globalization.CultureInfo.InvariantCulture),
            ["page"] = page,
            ["pageSize"] = pageSize,
        });
        return await http.SendAsync(new HttpRequestSpec("POST", new Uri(UsageEventsUrl), new Dictionary<string, string>
        {
            ["Cookie"] = "WorkosCursorSessionToken=" + session.SessionToken,
            ["Content-Type"] = "application/json",
            ["Origin"] = "https://cursor.com",
        }, body, 15), ct).ConfigureAwait(false);
    }

    private async Task<HttpResult?> SessionGet(string url, string token, CancellationToken ct)
    {
        if (SessionOf(token) is not { } session) return null;
        return await http.SendAsync(new HttpRequestSpec("GET", new Uri(url), new Dictionary<string, string>
        {
            ["Cookie"] = "WorkosCursorSessionToken=" + session.SessionToken,
        }, null, 10), ct).ConfigureAwait(false);
    }

    private Task<HttpResult> ConnectPost(string url, string token, CancellationToken ct) =>
        http.SendAsync(new HttpRequestSpec("POST", new Uri(url), new Dictionary<string, string>
        {
            ["Authorization"] = "Bearer " + token,
            ["Content-Type"] = "application/json",
            ["Connect-Protocol-Version"] = "1",
        }, Encoding.UTF8.GetBytes("{}"), 10), ct);

    /// The user id in the JWT subject ("auth0|user_x" names user_x) and the cookie value the dashboard takes.
    public static CursorSession? SessionOf(string accessToken)
    {
        var subject = PortJson.Str(OAuthResponses.JwtPayload(accessToken)?["sub"])?.Trim();
        if (string.IsNullOrEmpty(subject)) return null;
        var parts = subject.Split('|');
        var userId = parts.Length > 1 ? parts[1] : parts[0];
        return userId.Length == 0 ? null : new CursorSession(userId, $"{userId}%3A%3A{accessToken}");
    }
}
