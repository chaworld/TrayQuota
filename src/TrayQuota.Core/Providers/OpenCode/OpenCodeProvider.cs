using TrayQuota.Core.Models;
using TrayQuota.Core.Net;

namespace TrayQuota.Core.Providers.OpenCode;

/// Port of upstream refreshOpenCode. An account added with an API key reads usage alone (the key can't read the plan).
public sealed class OpenCodeProvider : IUsageProvider
{
    public ProviderKind Kind => ProviderKind.OpenCode;

    public IReadOnlyList<MetricDescriptor> Descriptors(Account account) =>
    [
        MetricDescriptor.Limit("session", "Session"),
        MetricDescriptor.Limit("weekly", "Weekly"),
        MetricDescriptor.Limit("monthly", "Monthly"),
    ];

    public async Task<ProviderSnapshot> ReadAsync(ProviderContext ctx, CancellationToken ct)
    {
        var credential = await ctx.CredentialAsync(ct).ConfigureAwait(false);
        var client = new OpenCodeUsageClient(ctx.Http);
        OAuthTokens? signIn = null;
        HttpResult response;
        if (credential is ApiKeyCredential key)
            response = await client.FetchUsageAsync(key.Key, null, ct).ConfigureAwait(false);
        else
        {
            var read = await ctx.OAuth.AuthorizedReadAsync(credential, OpenCodeLogin.RefreshAsync,
                t => client.FetchUsageAsync(t.AccessToken, t.Extra(OpenCodeLogin.OrgKey), ct), ct).ConfigureAwait(false);
            signIn = read.Tokens;
            response = read.Response;
        }
        if (response.Status == 403 && OpenCodeUsageMapper.ErrorType(response) == "EntitlementError")
            throw ProviderException.Unavailable("No OpenCode Go subscription on this account.");
        ProviderException.RequireSuccess(response, ProviderKind.OpenCode);
        var lines = OpenCodeUsageMapper.MeterLines(response, ctx.Now());

        var planRead = ctx.State.GetOrAdd("opencode.plan", () => new HourlyRead<string>());
        if (signIn != null && planRead.IsDue(ctx.Now(), ctx.Forced))
        {
            string? plan = null;
            try
            {
                var status = await client.FetchGoStatusAsync(signIn.AccessToken, signIn.Extra(OpenCodeLogin.OrgKey), ct).ConfigureAwait(false);
                ProviderException.RequireSuccess(status, ProviderKind.OpenCode);
                plan = OpenCodeUsageMapper.Plan(status);
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                AppLog.Warn($"{ctx.Account.CardId} OpenCode plan lookup failed; retrying in an hour: {e.Message}");
            }
            // A failed lookup clears the plan until the next try (upstream starts a fresh SecondaryRead).
            planRead.Record(plan, ctx.Now());
        }
        return ctx.Snapshot(planRead.Value, lines);
    }
}
