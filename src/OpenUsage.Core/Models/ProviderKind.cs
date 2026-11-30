namespace OpenUsage.Core.Models;

public enum ProviderKind
{
    Claude, Codex, Cursor, Amp, Antigravity, Copilot, Devin, Grok, Muse, Ollama, OpenCode, OpenRouter, Zai
}

public enum AuthMethod { OAuth, ApiKey, OrganizationToken }

public sealed record ProviderLink(string Label, Uri Url);

public static class ProviderKindInfo
{
    public static readonly ProviderKind[] All = Enum.GetValues<ProviderKind>();

    public static string Id(this ProviderKind kind) => kind.ToString().ToLowerInvariant();

    public static ProviderKind? FromId(string id)
    {
        foreach (var k in All)
            if (string.Equals(k.Id(), id, StringComparison.OrdinalIgnoreCase)) return k;
        return null;
    }

    public static string DisplayName(this ProviderKind kind) => kind switch
    {
        ProviderKind.Claude => "Claude",
        ProviderKind.Codex => "ChatGPT",
        ProviderKind.Cursor => "Cursor",
        ProviderKind.Amp => "Amp",
        ProviderKind.Antigravity => "Antigravity",
        ProviderKind.Copilot => "Copilot",
        ProviderKind.Devin => "Devin",
        ProviderKind.Grok => "Grok",
        ProviderKind.Muse => "Muse Code",
        ProviderKind.Ollama => "Ollama",
        ProviderKind.OpenCode => "OpenCode",
        ProviderKind.OpenRouter => "OpenRouter",
        ProviderKind.Zai => "Z.ai",
        _ => kind.ToString(),
    };

    public static AuthMethod DefaultAuth(this ProviderKind kind) => kind switch
    {
        ProviderKind.Ollama or ProviderKind.OpenRouter or ProviderKind.Zai => AuthMethod.ApiKey,
        _ => AuthMethod.OAuth,
    };

    /// The page where an API key is created, for API-key providers.
    public static Uri? KeyPage(this ProviderKind kind) => kind switch
    {
        ProviderKind.Ollama => new("https://ollama.com/settings/keys"),
        ProviderKind.OpenRouter => new("https://openrouter.ai/settings/management-keys"),
        ProviderKind.Zai => new("https://z.ai/manage-apikey/apikey-list"),
        _ => null,
    };

    public static IReadOnlyList<ProviderLink> Links(this ProviderKind kind)
    {
        static ProviderLink L(string label, string url) => new(label, new Uri(url));
        return kind switch
        {
            ProviderKind.Claude => [L("Status Page", "https://status.claude.com/"), L("Usage Dashboard", "https://claude.ai/settings/usage")],
            ProviderKind.Codex => [L("Status Page", "https://status.openai.com/"), L("Usage Dashboard", "https://chatgpt.com/settings/usage")],
            ProviderKind.Cursor => [L("Status Page", "https://status.cursor.com/"), L("Usage Dashboard", "https://www.cursor.com/dashboard")],
            ProviderKind.Amp => [L("Usage Dashboard", "https://ampcode.com/settings")],
            ProviderKind.Antigravity => [],
            ProviderKind.Copilot => [L("Status Page", "https://www.githubstatus.com/"), L("Usage Dashboard", "https://github.com/settings/billing")],
            ProviderKind.Devin => [L("Usage Dashboard", "https://app.devin.ai/settings/plans")],
            ProviderKind.Grok => [L("Usage Dashboard", "https://grok.com/?_s=usage")],
            ProviderKind.Muse => [L("Usage Dashboard", "https://dev.meta.ai/usage")],
            ProviderKind.Ollama => [L("Usage Dashboard", "https://ollama.com/settings"), L("API Keys", "https://ollama.com/settings/keys")],
            ProviderKind.OpenCode => [L("Status Page", "https://status.opencode.ai/"), L("Usage Dashboard", "https://opencode.ai/console")],
            ProviderKind.OpenRouter => [L("Status Page", "https://status.openrouter.ai/"), L("Usage Dashboard", "https://openrouter.ai/activity"), L("Credits", "https://openrouter.ai/settings/credits")],
            ProviderKind.Zai => [L("Usage Dashboard", "https://z.ai/manage-apikey/coding-plan/personal/my-plan"), L("API Keys", "https://z.ai/manage-apikey/apikey-list")],
            _ => [],
        };
    }
}
