using System.Security.Cryptography;
using System.Text.Json;
using TrayQuota.Core.Dashboard;
using TrayQuota.Core.Models;
using TrayQuota.Core.Providers;

namespace TrayQuota.Core.Storage;

public static class AppPaths
{
    /// %APPDATA%\TrayQuota, or TRAYQUOTA_HOME when set (demo, tests).
    public static string Root
    {
        get
        {
            var home = Environment.GetEnvironmentVariable("TRAYQUOTA_HOME");
            if (!string.IsNullOrWhiteSpace(home))
            {
                if (!Directory.Exists(home)) CreatePrivate(home);
                else if (_checkedHome != home) { _checkedHome = home; RestrictIfEmpty(home); }
                return home;
            }
            return _default ??= DefaultRoot();
        }
    }

    private static string? _default;
    private static string? _checkedHome;

    /// An existing TRAYQUOTA_HOME gets the private ACL only while it is empty, so a folder the user already keeps
    /// other things in is never re-permissioned behind their back; a non-empty one that others can read is logged.
    private static void RestrictIfEmpty(string path)
    {
        if (!OperatingSystem.IsWindows()) return;
        try
        {
            var dir = new DirectoryInfo(path);
            if (!dir.EnumerateFileSystemInfos().Any()) dir.SetAccessControl(PrivateAcl());
            else if (!dir.GetAccessControl().AreAccessRulesProtected)
                AppLog.Warn("TRAYQUOTA_HOME inherits its permissions from its parent; other users may be able to read it");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            AppLog.Warn($"could not check the permissions of TRAYQUOTA_HOME: {e.GetType().Name}");
        }
    }

    /// %APPDATA%\TrayQuota. Builds before the rename kept their data in %APPDATA%\OpenUsage: that folder is moved
    /// over once, and kept in use if it can't be moved (another copy still running), so no account is lost.
    private static string DefaultRoot()
    {
        var appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        var root = Path.Combine(appData, "TrayQuota");
        var legacy = Path.Combine(appData, "OpenUsage");
        // A junction or symlink named OpenUsage would carry the move (and our data) to wherever it points.
        if (!Directory.Exists(root) && Directory.Exists(legacy) &&
            !new DirectoryInfo(legacy).Attributes.HasFlag(FileAttributes.ReparsePoint))
        {
            try { Directory.Move(legacy, root); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return legacy; }
        }
        if (!Directory.Exists(root)) CreatePrivate(root);
        return root;
    }

    /// A new data folder is readable only by this user (plus SYSTEM and Administrators), whatever its parent
    /// allows: TRAYQUOTA_HOME may point somewhere shared, like C:\TrayQuota, where other users could otherwise read
    /// the account list or redirect a provider by editing it. Files and subfolders inherit this.
    private static void CreatePrivate(string path)
    {
        if (!OperatingSystem.IsWindows()) { Directory.CreateDirectory(path); return; }
        PrivateAcl().CreateDirectory(path);
    }

    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private static System.Security.AccessControl.DirectorySecurity PrivateAcl()
    {
        var acl = new System.Security.AccessControl.DirectorySecurity();
        acl.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        const System.Security.AccessControl.InheritanceFlags inherit =
            System.Security.AccessControl.InheritanceFlags.ContainerInherit | System.Security.AccessControl.InheritanceFlags.ObjectInherit;
        foreach (var who in new System.Security.Principal.IdentityReference[]
                 {
                     System.Security.Principal.WindowsIdentity.GetCurrent().User!,
                     new System.Security.Principal.SecurityIdentifier(System.Security.Principal.WellKnownSidType.LocalSystemSid, null),
                     new System.Security.Principal.SecurityIdentifier(System.Security.Principal.WellKnownSidType.BuiltinAdministratorsSid, null),
                 })
            acl.AddAccessRule(new System.Security.AccessControl.FileSystemAccessRule(who,
                System.Security.AccessControl.FileSystemRights.FullControl, inherit,
                System.Security.AccessControl.PropagationFlags.None, System.Security.AccessControl.AccessControlType.Allow));
        return acl;
    }

    public static string File(string name) => Path.Combine(Root, name);
    public static string Accounts => File("accounts.json");
    public static string Snapshots => File("snapshots.json");
    public static string Layout => File("layout.json");
    public static string Settings => File("settings.json");
    public static string ClaudeRateLimits => File("claude-ratelimits.json");
    public static string Credentials { get { var d = File("credentials"); Directory.CreateDirectory(d); return d; } }
    public static string Logs { get { var d = File("logs"); Directory.CreateDirectory(d); return d; } }
}

/// Atomic JSON files (write temp, then replace).
public static class JsonFile
{
    public static T? Read<T>(string path)
    {
        try
        {
            if (!File.Exists(path)) return default;
            using var s = File.OpenRead(path);
            return JsonSerializer.Deserialize<T>(s, Json.Options);
        }
        catch (Exception e) when (e is JsonException or IOException or NotSupportedException)
        {
            AppLog.Error($"could not read {Path.GetFileName(path)}: {e.Message}");
            return default;
        }
    }

    public static void Write<T>(string path, T value)
    {
        var tmp = path + ".tmp";
        File.WriteAllBytes(tmp, JsonSerializer.SerializeToUtf8Bytes(value, Json.Options));
        File.Move(tmp, path, overwrite: true);
    }
}

/// The user's accounts, in their saved order.
public sealed class AccountStore
{
    private readonly object _gate = new();
    private List<Account> _accounts;
    public event Action? Changed;

    public AccountStore() => _accounts = JsonFile.Read<List<Account>>(AppPaths.Accounts) ?? [];

    public IReadOnlyList<Account> Accounts { get { lock (_gate) return _accounts.ToList(); } }

    public Account? Find(string cardId) => Accounts.FirstOrDefault(a => a.CardId == cardId);

    /// A new account goes to the bottom of its provider's accounts; a new provider to the bottom.
    public void Add(Account account)
    {
        lock (_gate)
        {
            var last = _accounts.FindLastIndex(a => a.Kind == account.Kind);
            if (last >= 0) _accounts.Insert(last + 1, account); else _accounts.Add(account);
            Save();
        }
        Changed?.Invoke();
    }

    public void Update(Account account)
    {
        lock (_gate)
        {
            var i = _accounts.FindIndex(a => a.Id == account.Id);
            if (i < 0) return;
            _accounts[i] = account;
            Save();
        }
        Changed?.Invoke();
    }

    public void Remove(Guid id)
    {
        lock (_gate) { _accounts.RemoveAll(a => a.Id == id); Save(); }
        Changed?.Invoke();
    }

    /// Moves an account one place within its provider.
    public void Move(Guid id, int delta)
    {
        lock (_gate)
        {
            var i = _accounts.FindIndex(a => a.Id == id);
            if (i < 0) return;
            var kind = _accounts[i].Kind;
            var j = i + delta;
            while (j >= 0 && j < _accounts.Count && _accounts[j].Kind != kind) j += Math.Sign(delta);
            if (j < 0 || j >= _accounts.Count) return;
            (_accounts[i], _accounts[j]) = (_accounts[j], _accounts[i]);
            Save();
        }
        Changed?.Invoke();
    }

    /// Reorders providers as blocks, keeping each provider's accounts together.
    public void MoveProvider(ProviderKind kind, int delta)
    {
        lock (_gate)
        {
            var order = _accounts.Select(a => a.Kind).Distinct().ToList();
            var i = order.IndexOf(kind);
            var j = i + delta;
            if (i < 0 || j < 0 || j >= order.Count) return;
            (order[i], order[j]) = (order[j], order[i]);
            _accounts = order.SelectMany(k => _accounts.Where(a => a.Kind == k)).ToList();
            Save();
        }
        Changed?.Invoke();
    }

    private void Save() => JsonFile.Write(AppPaths.Accounts, _accounts);
}

/// One DPAPI-protected file per account.
[System.Runtime.Versioning.SupportedOSPlatform("windows")]
public sealed class CredentialVault
{
    private static readonly byte[] Entropy = "OpenUsage.Windows.v1"u8.ToArray();

    private static string PathOf(Guid id) => Path.Combine(AppPaths.Credentials, id.ToString("N") + ".bin");

    public AccountCredential? Load(Guid id)
    {
        var path = PathOf(id);
        if (!File.Exists(path)) return null;
        try
        {
            var plain = ProtectedData.Unprotect(File.ReadAllBytes(path), Entropy, DataProtectionScope.CurrentUser);
            return JsonSerializer.Deserialize<AccountCredential>(plain, Json.Options);
        }
        catch (Exception e) when (e is CryptographicException or JsonException or IOException or UnauthorizedAccessException)
        {
            AppLog.Error($"credential for {id:N} could not be read: {e.GetType().Name}");
            return null;
        }
    }

    public void Save(Guid id, AccountCredential credential)
    {
        var plain = JsonSerializer.SerializeToUtf8Bytes(credential, Json.Options);
        var path = PathOf(id);
        var tmp = path + ".tmp";
        File.WriteAllBytes(tmp, ProtectedData.Protect(plain, Entropy, DataProtectionScope.CurrentUser));
        File.Move(tmp, path, overwrite: true);
    }

    public void Delete(Guid id)
    {
        var path = PathOf(id);
        // The .tmp is a whole encrypted copy left behind if a save was cut short.
        foreach (var file in new[] { path, path + ".tmp" })
        {
            try { File.Delete(file); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                AppLog.Error($"credential file for {id:N} could not be deleted: {e.GetType().Name}");
            }
        }
    }

    public ICredentialAccess For(Guid id) => new VaultAccess(this, id);

    private sealed class VaultAccess(CredentialVault vault, Guid id) : ICredentialAccess
    {
        private readonly SemaphoreSlim _gate = new(1, 1);
        public async Task<AccountCredential?> LoadAsync(CancellationToken ct = default)
        {
            await _gate.WaitAsync(ct).ConfigureAwait(false);
            try { return vault.Load(id); } finally { _gate.Release(); }
        }
        public async Task SaveAsync(AccountCredential credential, CancellationToken ct = default)
        {
            await _gate.WaitAsync(ct).ConfigureAwait(false);
            try { vault.Save(id, credential); } finally { _gate.Release(); }
        }
    }
}

/// Last good snapshot per account, shown at launch and read by the CLI.
public sealed class SnapshotCache
{
    private readonly object _gate = new();
    private readonly Dictionary<string, ProviderSnapshot> _snapshots;

    public SnapshotCache() => _snapshots = JsonFile.Read<Dictionary<string, ProviderSnapshot>>(AppPaths.Snapshots) ?? new();

    public ProviderSnapshot? Get(string cardId) { lock (_gate) return _snapshots.GetValueOrDefault(cardId); }
    public IReadOnlyDictionary<string, ProviderSnapshot> All { get { lock (_gate) return new Dictionary<string, ProviderSnapshot>(_snapshots); } }

    public void Set(ProviderSnapshot s) { lock (_gate) { _snapshots[s.CardId] = s; JsonFile.Write(AppPaths.Snapshots, _snapshots); } }

    public void Remove(string cardId) { lock (_gate) { if (_snapshots.Remove(cardId)) JsonFile.Write(AppPaths.Snapshots, _snapshots); } }

    public void Retain(IEnumerable<string> cardIds)
    {
        var keep = cardIds.ToHashSet();
        lock (_gate)
        {
            var gone = _snapshots.Keys.Where(k => !keep.Contains(k)).ToList();
            foreach (var k in gone) _snapshots.Remove(k);
            if (gone.Count > 0) JsonFile.Write(AppPaths.Snapshots, _snapshots);
        }
    }
}

public sealed record LayoutData
{
    /// Metric ids ("{cardId}.{key}") hidden everywhere.
    public HashSet<string> Hidden { get; init; } = new();
    public HashSet<string> Pinned { get; init; } = new();
    /// Per account, metric keys in the user's order (keys missing here go last, in provider order).
    public Dictionary<string, List<string>> MetricOrder { get; init; } = new();
}

public sealed class LayoutStore
{
    private readonly object _gate = new();
    public LayoutData Data { get; private set; }
    public event Action? Changed;

    public LayoutStore() => Data = JsonFile.Read<LayoutData>(AppPaths.Layout) ?? new LayoutData();

    public bool IsHidden(string metricId) => Data.Hidden.Contains(metricId);
    public bool IsPinned(string metricId) => Data.Pinned.Contains(metricId);

    public void SetHidden(string metricId, bool hidden)
    {
        Mutate(d => { if (hidden) { d.Hidden.Add(metricId); d.Pinned.Remove(metricId); } else d.Hidden.Remove(metricId); });
    }

    public void SetPinned(string metricId, bool pinned)
    {
        Mutate(d => { if (pinned && !d.Hidden.Contains(metricId)) d.Pinned.Add(metricId); else d.Pinned.Remove(metricId); });
    }

    public IReadOnlyList<MetricDescriptor> Ordered(string cardId, IReadOnlyList<MetricDescriptor> descriptors)
    {
        if (!Data.MetricOrder.TryGetValue(cardId, out var order)) return descriptors;
        return descriptors.Select((d, i) => (d, rank: order.IndexOf(d.Key) is var r && r >= 0 ? r : order.Count + i))
            .OrderBy(x => x.rank).Select(x => x.d).ToList();
    }

    public void MoveMetric(string cardId, IReadOnlyList<MetricDescriptor> descriptors, string key, int delta)
    {
        var keys = Ordered(cardId, descriptors).Select(d => d.Key).ToList();
        var i = keys.IndexOf(key);
        var j = i + delta;
        if (i < 0 || j < 0 || j >= keys.Count) return;
        (keys[i], keys[j]) = (keys[j], keys[i]);
        Mutate(d => d.MetricOrder[cardId] = keys);
    }

    public void ForgetAccount(string cardId) => Mutate(d =>
    {
        d.Hidden.RemoveWhere(id => id.StartsWith(cardId + ".", StringComparison.Ordinal));
        d.Pinned.RemoveWhere(id => id.StartsWith(cardId + ".", StringComparison.Ordinal));
        d.MetricOrder.Remove(cardId);
    });

    private void Mutate(Action<LayoutData> change)
    {
        lock (_gate)
        {
            change(Data);
            JsonFile.Write(AppPaths.Layout, Data);
        }
        Changed?.Invoke();
    }
}

public enum ThemeSetting { System, Light, Dark }
public enum TimeFormat { Auto, H12, H24 }
public enum DefaultTab { Priority, AllUsage }

public sealed record AlertSetting(bool Priority = true, bool Notify = false);

public sealed record AppSettings
{
    public bool LaunchAtLogin { get; init; }
    public DefaultTab DefaultTab { get; init; } = DefaultTab.Priority;
    /// e.g. "Ctrl+Alt+U"; empty = none.
    public string GlobalShortcut { get; init; } = "Ctrl+Alt+U";
    public ThemeSetting Theme { get; init; } = ThemeSetting.System;
    public TimeFormat TimeFormat { get; init; } = TimeFormat.Auto;
    /// 0 = app icon only, 1–5.
    public int MaxTrayItems { get; init; } = 3;
    public bool AlwaysShowInTray { get; init; }
    public DisplayMode ShowUsageAs { get; init; } = DisplayMode.Used;
    public ResetDisplay ResetTimes { get; init; } = ResetDisplay.Relative;
    public bool PaceMarks { get; init; }
    public int WarningPercent { get; init; } = 30;
    public int CriticalPercent { get; init; } = 10;
    public AlertSetting WarningAlert { get; init; } = new();
    public AlertSetting CriticalAlert { get; init; } = new();
    public AlertSetting BurningFastAlert { get; init; } = new();
    public AlertSetting UseItOrLoseItAlert { get; init; } = new();
    public bool PrivacyMode { get; init; }
    /// socks5://host:port, http://host:port or https://…; empty = direct.
    public string Proxy { get; init; } = "";
    public LogLevel LogLevel { get; init; } = LogLevel.Info;

    public PriorityLimits Limits => new(WarningPercent, CriticalPercent);
}

public sealed class SettingsStore
{
    public AppSettings Value { get; private set; }
    public event Action? Changed;

    public SettingsStore() => Value = JsonFile.Read<AppSettings>(AppPaths.Settings) ?? new AppSettings();

    public void Update(Func<AppSettings, AppSettings> change)
    {
        Value = change(Value);
        JsonFile.Write(AppPaths.Settings, Value);
        Changed?.Invoke();
    }
}
