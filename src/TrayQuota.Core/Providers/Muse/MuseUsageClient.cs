using System.Text;
using System.Text.Json.Nodes;
using TrayQuota.Core.Models;
using TrayQuota.Core.Net;
using TrayQuota.Core.Providers.Grok;

namespace TrayQuota.Core.Providers.Muse;

/// The fields TrayQuota reads from Muse Code's key response, and nothing else. The response also carries the
/// account's Model API key; it is never copied into this record.
internal sealed record MuseAccount(bool IsSubscribed, string? Plan, string? Email, MuseUsage? Usage);

internal sealed record MuseUsage(MuseWindow? Window, MuseWindow? Weekly);

internal sealed record MuseWindow(double UsedPercent, DateTimeOffset? ResetsAt);

/// Port of upstream MuseUsageClient: the request the Muse CLI makes at startup.
internal sealed class MuseUsageClient(IHttp http)
{
    public const string KeyUrl = "https://api.meta.ai/muse-code/key";

    public async Task<MuseAccount> AccountAsync(string token, CancellationToken ct)
    {
        var response = await http.SendAsync(new HttpRequestSpec("POST", new Uri(KeyUrl),
            new Dictionary<string, string>
            {
                ["Authorization"] = $"Bearer {token}",
                ["Content-Type"] = "application/json",
                ["Accept"] = "application/json",
                ["x-api-version"] = "1.0.0",
            }, Encoding.UTF8.GetBytes("""{"onboard":false}""")), ct).ConfigureAwait(false);
        ProviderException.RequireSuccess(response, ProviderKind.Muse);
        return Decode(response.Json() as JsonObject);
    }

    private static MuseAccount Decode(JsonObject? j)
    {
        // is_subs_active is required and must be a boolean; a window needs a numeric used_percent.
        if (j == null || ParseKit.Bool(j["is_subs_active"]) is not { } subscribed) throw ProviderException.Invalid();
        MuseUsage? usage = null;
        if (j["subs_usage"] is { } rawUsage)
        {
            if (rawUsage is not JsonObject u) throw ProviderException.Invalid();
            usage = new MuseUsage(Window(u["window"]), Window(u["weekly"]));
        }
        return new MuseAccount(subscribed, ParseKit.Str(j["subs_tier_name"]), ParseKit.Str(j["user_email"]), usage);
    }

    private static MuseWindow? Window(JsonNode? n)
    {
        if (n == null) return null;
        if (n is not JsonObject o || ParseKit.Number(o["used_percent"]) is not { } used) throw ProviderException.Invalid();
        DateTimeOffset? reset = o["resets_at"] is { } r ? ParseKit.Number(r) is { } secs
            ? ParseKit.FromEpochMs(secs * 1000) : throw ProviderException.Invalid() : null;
        return new MuseWindow(used, reset);
    }
}
