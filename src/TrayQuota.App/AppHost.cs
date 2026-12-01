using System.Net;
using System.Windows;
using System.Windows.Threading;
using TrayQuota.App.Demo;
using TrayQuota.App.Platform;
using TrayQuota.App.Tray;
using TrayQuota.App.UI;
using TrayQuota.Core;
using TrayQuota.Core.Dashboard;
using TrayQuota.Core.Engine;
using TrayQuota.Core.Models;
using TrayQuota.Core.Net;
using TrayQuota.Core.Providers;
using TrayQuota.Core.Storage;

namespace TrayQuota.App;

/// The composition root: stores, the refresh engine, the tray, the panel, notifications.
public sealed class AppHost : IDisposable
{
    private readonly Dispatcher _ui;
    private readonly CancellationTokenSource _quit = new();
    private readonly BurningFast _burning = new();
    private readonly NotificationEvaluator _notifier;
    private bool _recomputeQueued;

    public bool IsDemo { get; }
    public AccountStore Accounts { get; }
    public CredentialVault Vault { get; } = new();
    public LayoutStore Layout { get; }
    public SettingsStore Settings { get; }
    public IHttp Http { get; private set; }
    public RefreshEngine Engine { get; }
    public TrayController Tray { get; }
    public PanelWindow Panel { get; }
    public GlobalHotKey HotKey { get; }
    public MemoryTrim Trim { get; }
    public bool HotKeyFailed { get; private set; }

    public IReadOnlyList<DashboardAccount> Dashboard { get; private set; } = [];
    public PriorityBoard Board { get; private set; } = PriorityBoard.Make([], new HashSet<string>(), null, false, DateTimeOffset.UtcNow);
    public event Action? Updated;

    public AppHost(bool demo)
    {
        _ui = Dispatcher.CurrentDispatcher;
        IsDemo = demo;
        Formatters.Chinese = true;
        Formatters.Translate = Zh.T;
        if (demo) DemoData.Prepare();
        AppLog.FilePath = Path.Combine(AppPaths.Logs, "trayquota.log");
        Accounts = new AccountStore();
        Layout = new LayoutStore();
        Settings = new SettingsStore();
        AppLog.Level = Settings.Value.LogLevel;
        if (!demo && ProxySetting.Sanitize(Settings.Value.Proxy) is { HadCredentials: true } stored)
        {
            AppLog.Warn("removed a user name and password from the saved proxy setting; they were never used");
            Settings.Update(s => s with { Proxy = stored.Value });
        }
        Http = MakeHttp(Settings.Value.Proxy);
        var memory = new Dictionary<Guid, MemoryCredentials>();
        Engine = demo
            ? new RefreshEngine(Http, id => memory.TryGetValue(id, out var m) ? m : memory[id] = new MemoryCredentials(null),
                new SnapshotCacheStore(new SnapshotCache()), new MemoryRateLimitWindows(), providers: DemoData.Provider)
            : new RefreshEngine(new LateHttp(this), Vault.For, new SnapshotCacheStore(new SnapshotCache()), new FileRateLimitWindows());
        _notifier = new NotificationEvaluator((title, subtitle, body) => { Tray!.Notify(title, $"{subtitle}\n{body}"); return true; });

        Tray = new TrayController();
        Panel = new PanelWindow(this);
        Trim = new MemoryTrim(_ui, () => !Panel.IsVisible);
        HotKey = new GlobalHotKey();
        HotKey.Pressed += () => Panel.Toggle();
        HotKeyFailed = !HotKey.Set(Settings.Value.GlobalShortcut);

        Tray.Clicked += () => Panel.Toggle();
        Tray.SettingsRequested += () => Panel.ShowScreen(Screen.Settings);
        Tray.RefreshRequested += () => _ = RefreshAllAsync(force: true);
        Tray.QuitRequested += Quit;

        Accounts.Changed += () => { Engine.Apply(Accounts.Accounts); QueueRecompute(); };
        Engine.Changed += QueueRecompute;
        Layout.Changed += QueueRecompute;
        Settings.Changed += OnSettingsChanged;
        ApplyTimeFormat();
        Engine.Apply(Accounts.Accounts);
        Recompute();
        _ = Engine.RunAsync(_quit.Token);
        var timer = new DispatcherTimer(TimeSpan.FromSeconds(30), DispatcherPriority.Background, (_, _) => QueueRecompute(), _ui);
        timer.Start();
        Trim.Soon();
    }

    /// The live proxy setting, read on every request.
    private sealed class LateHttp(AppHost host) : IHttp
    {
        public Task<HttpResult> SendAsync(HttpRequestSpec request, CancellationToken ct) => host.Http.SendAsync(request, ct);
    }

    private static IHttp MakeHttp(string proxy)
    {
        if (string.IsNullOrWhiteSpace(proxy)) return new NetHttp(null);
        try { return new NetHttp(new WebProxy(new Uri(ProxySetting.Sanitize(proxy).Value))); }
        catch (UriFormatException) { AppLog.Error("the proxy setting is not a valid URL; connecting directly"); return new NetHttp(null); }
    }

    private void OnSettingsChanged()
    {
        var s = Settings.Value;
        AppLog.Level = s.LogLevel;
        Http = MakeHttp(s.Proxy);
        HotKeyFailed = !HotKey.Set(s.GlobalShortcut);
        ApplyTimeFormat();
        Panel.ApplyTheme();
        QueueRecompute();
    }

    private void ApplyTimeFormat() => Formatters.Use24Hour = Settings.Value.TimeFormat switch
    {
        TimeFormat.H12 => false,
        TimeFormat.H24 => true,
        _ => null,
    };

    public bool IsDark => Settings.Value.Theme switch
    {
        ThemeSetting.Dark => true,
        ThemeSetting.Light => false,
        _ => SystemTheme.AppsUseDark,
    };

    public void QueueRecompute()
    {
        if (_recomputeQueued) return;
        _recomputeQueued = true;
        _ui.BeginInvoke(DispatcherPriority.Background, () => { _recomputeQueued = false; Recompute(); });
    }

    private void Recompute()
    {
        var now = DateTimeOffset.UtcNow;
        var s = Settings.Value;
        Dashboard = DashboardBuilder.Accounts(Engine, Layout, s);
        var rows = Dashboard.SelectMany(a => a.Rows).ToList();
        var burning = s.BurningFastAlert.Priority ? _burning : null;
        Board = PriorityBoard.Make(Dashboard, Layout.Data.Pinned, burning, s.UseItOrLoseItAlert.Priority, now);
        _burning.Update(rows, now);
        Tray.Update(TrayContent.Build(Board, s.MaxTrayItems, s.AlwaysShowInTray), SystemTheme.AppsUseDark);
        var names = Dashboard.ToDictionary(a => a.Account.CardId, a => a.Account.FullName);
        _notifier.Evaluate(rows, m => m switch
        {
            Milestone.Critical => s.CriticalAlert.Notify,
            Milestone.Warning => s.WarningAlert.Notify,
            Milestone.BurningFast => s.BurningFastAlert.Notify,
            _ => s.UseItOrLoseItAlert.Notify,
        }, id => names.GetValueOrDefault(id, id), now);
        Updated?.Invoke();
        if (!Panel.IsVisible) Trim.AfterWork();
    }

    public Task RefreshAllAsync(bool force) => Engine.RefreshAllAsync(force, _quit.Token);
    public Task RefreshAsync(string cardId, bool force) => Engine.RefreshAsync(cardId, force, _quit.Token);

    /// Adds a signed-in account, or replaces the credential of the account it already is.
    public Account AddAccount(ProviderKind kind, LoginResult result)
    {
        var identity = result.Credential.Identity;
        var existing = identity == null ? null : Accounts.Accounts.FirstOrDefault(a =>
            a.Kind == kind && a.Organization == result.Organization && Vault.Load(a.Id)?.Identity == identity);
        if (existing != null)
        {
            SaveCredential(existing.Id, result.Credential);
            _ = RefreshAsync(existing.CardId, force: true);
            return existing;
        }
        var account = Account.Create(kind, result.Label, result.Organization, result.Domain);
        SaveCredential(account.Id, result.Credential);
        Accounts.Add(account);
        _ = RefreshAsync(account.CardId, force: true);
        return account;
    }

    /// Sign In Again / Replace Key: a new credential for the same account.
    public void ReplaceCredential(Account account, LoginResult result)
    {
        SaveCredential(account.Id, result.Credential);
        Engine.Reset(account.CardId);
        _ = RefreshAsync(account.CardId, force: true);
    }

    private void SaveCredential(Guid id, AccountCredential credential)
    {
        if (IsDemo) return;
        Vault.Save(id, credential);
    }

    public void RemoveAccount(Account account)
    {
        Accounts.Remove(account.Id);
        if (!IsDemo) Vault.Delete(account.Id);
        Layout.ForgetAccount(account.CardId);
    }

    public void Rename(Account account, string label)
    {
        if (string.IsNullOrWhiteSpace(label)) return;
        Accounts.Update(account with { Label = label.Trim() });
    }

    public void Quit()
    {
        _quit.Cancel();
        Dispose();
        Application.Current.Shutdown();
    }

    public void Dispose()
    {
        Tray.Dispose();
        HotKey.Dispose();
    }
}
