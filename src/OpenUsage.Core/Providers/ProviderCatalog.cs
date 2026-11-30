using OpenUsage.Core.Models;
using OpenUsage.Core.Net;
using OpenUsage.Core.Providers.Amp;
using OpenUsage.Core.Providers.Antigravity;
using OpenUsage.Core.Providers.Claude;
using OpenUsage.Core.Providers.Codex;
using OpenUsage.Core.Providers.Copilot;
using OpenUsage.Core.Providers.Cursor;
using OpenUsage.Core.Providers.Devin;
using OpenUsage.Core.Providers.Grok;
using OpenUsage.Core.Providers.Muse;
using OpenUsage.Core.Providers.Ollama;
using OpenUsage.Core.Providers.OpenCode;
using OpenUsage.Core.Providers.OpenRouter;
using OpenUsage.Core.Providers.Zai;

namespace OpenUsage.Core.Providers;

public static class ProviderCatalog
{
    private static readonly Dictionary<ProviderKind, IUsageProvider> Providers = new()
    {
        [ProviderKind.Claude] = new ClaudeProvider(),
        [ProviderKind.Codex] = new CodexProvider(),
        [ProviderKind.Cursor] = new CursorProvider(),
        [ProviderKind.Amp] = new AmpProvider(),
        [ProviderKind.Antigravity] = new AntigravityProvider(),
        [ProviderKind.Copilot] = new CopilotProvider(),
        [ProviderKind.Devin] = new DevinProvider(),
        [ProviderKind.Grok] = new GrokProvider(),
        [ProviderKind.Muse] = new MuseProvider(),
        [ProviderKind.Ollama] = new OllamaProvider(),
        [ProviderKind.OpenCode] = new OpenCodeProvider(),
        [ProviderKind.OpenRouter] = new OpenRouterProvider(),
        [ProviderKind.Zai] = new ZaiProvider(),
    };

    public static IUsageProvider Provider(ProviderKind kind) => Providers[kind];

    public static IProviderLogin Login(ProviderKind kind, IHttp http, LoginVariant variant = LoginVariant.Default) => kind switch
    {
        ProviderKind.Claude => new ClaudeLogin(http),
        ProviderKind.Codex => new CodexLogin(http),
        ProviderKind.Cursor => new CursorLogin(http),
        ProviderKind.Amp => new AmpLogin(http),
        ProviderKind.Antigravity => new AntigravityLogin(http),
        ProviderKind.Copilot => variant == LoginVariant.CopilotOrganization ? new CopilotOrgLogin(http) : new CopilotLogin(http),
        ProviderKind.Devin => new DevinLogin(http),
        ProviderKind.Grok => new GrokLogin(http),
        ProviderKind.Muse => new MuseLogin(http),
        ProviderKind.Ollama => new OllamaLogin(http),
        ProviderKind.OpenCode => new OpenCodeLogin(http),
        ProviderKind.OpenRouter => new OpenRouterLogin(http),
        ProviderKind.Zai => new ZaiLogin(http),
        _ => throw new ArgumentOutOfRangeException(nameof(kind)),
    };
}

/// Helpers for API-key logins: one usage read proves the key before it's saved.
public static class ApiKeyLogins
{
    public static async Task<ProviderSnapshot> ValidateAsync(ProviderKind kind, string key, IHttp http, CancellationToken ct, Account? account = null)
    {
        account ??= Account.Create(kind, kind.DisplayName() + " Account");
        var creds = new MemoryCredentials(new ApiKeyCredential(key));
        var ctx = new ProviderContext
        {
            Account = account,
            Http = http,
            Credentials = creds,
            State = new ProviderState(),
            OAuth = new OAuthHelper(account, creds, http, () => DateTimeOffset.UtcNow),
            Forced = true,
        };
        return await ProviderCatalog.Provider(kind).ReadAsync(ctx, ct).ConfigureAwait(false);
    }

    /// Asks for the key; null when cancelled or blank.
    public static async Task<string> AskKeyAsync(ILoginUi ui, ProviderKind kind, CancellationToken ct)
    {
        var key = (await ui.AskTextAsync($"{kind.DisplayName()} API Key", $"Paste a key from {kind.KeyPage()}", true, ct).ConfigureAwait(false))?.Trim();
        if (string.IsNullOrEmpty(key)) throw LoginException.Cancelled();
        return key;
    }
}

/// An in-memory credential, for checking a new sign-in or key before it's stored.
public sealed class MemoryCredentials(AccountCredential? credential) : ICredentialAccess
{
    public AccountCredential? Credential { get; private set; } = credential;
    public Task<AccountCredential?> LoadAsync(CancellationToken ct = default) => Task.FromResult(Credential);
    public Task SaveAsync(AccountCredential credential, CancellationToken ct = default) { Credential = credential; return Task.CompletedTask; }
}
