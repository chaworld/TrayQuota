using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using Microsoft.Win32;
using TrayQuota.Core;

namespace TrayQuota.App.Platform;

/// A system-wide shortcut via RegisterHotKey on a hidden message window.
public sealed class GlobalHotKey : IDisposable
{
    private const int WmHotKey = 0x0312;
    private const int Id = 0x4F55;
    private readonly HwndSource _source;
    private bool _registered;
    public event Action? Pressed;

    public GlobalHotKey()
    {
        _source = new HwndSource(new HwndSourceParameters("TrayQuotaHotKey") { Width = 0, Height = 0, WindowStyle = 0 });
        _source.AddHook(Hook);
    }

    /// "Ctrl+Alt+U" → registered; empty → none. Returns false when another app owns it or it doesn't parse.
    public bool Set(string shortcut)
    {
        Clear();
        if (string.IsNullOrWhiteSpace(shortcut)) return true;
        if (!TryParse(shortcut, out var mods, out var key)) return false;
        _registered = RegisterHotKey(_source.Handle, Id, mods | 0x4000 /* MOD_NOREPEAT */, (uint)KeyInterop.VirtualKeyFromKey(key));
        if (!_registered) AppLog.Warn($"global shortcut {shortcut} is taken by another app");
        return _registered;
    }

    public static bool TryParse(string text, out uint modifiers, out Key key)
    {
        modifiers = 0;
        key = Key.None;
        foreach (var part in text.Split('+', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            switch (part.ToLowerInvariant())
            {
                case "ctrl" or "control": modifiers |= 0x2; break;
                case "alt": modifiers |= 0x1; break;
                case "shift": modifiers |= 0x4; break;
                case "win": modifiers |= 0x8; break;
                default:
                    if (!Enum.TryParse(part.Length == 1 && char.IsDigit(part[0]) ? "D" + part : part, true, out key)) return false;
                    break;
            }
        }
        return key != Key.None && modifiers != 0;
    }

    public static string Format(ModifierKeys mods, Key key)
    {
        var parts = new List<string>();
        if (mods.HasFlag(ModifierKeys.Control)) parts.Add("Ctrl");
        if (mods.HasFlag(ModifierKeys.Alt)) parts.Add("Alt");
        if (mods.HasFlag(ModifierKeys.Shift)) parts.Add("Shift");
        if (mods.HasFlag(ModifierKeys.Windows)) parts.Add("Win");
        var k = key.ToString();
        parts.Add(k.Length == 2 && k[0] == 'D' && char.IsDigit(k[1]) ? k[1..] : k);
        return string.Join("+", parts);
    }

    private IntPtr Hook(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WmHotKey && wParam.ToInt32() == Id) { Pressed?.Invoke(); handled = true; }
        return IntPtr.Zero;
    }

    private void Clear()
    {
        if (_registered) UnregisterHotKey(_source.Handle, Id);
        _registered = false;
    }

    public void Dispose() { Clear(); _source.Dispose(); }

    [DllImport("user32.dll", SetLastError = true)] private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool UnregisterHotKey(IntPtr hWnd, int id);
}

/// Launch at login: HKCU\...\Run.
public static class Autostart
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string Name = "TrayQuota";

    public static bool IsEnabled
    {
        get { using var k = Registry.CurrentUser.OpenSubKey(RunKey); return k?.GetValue(Name) is string; }
    }

    public static void Set(bool enabled)
    {
        using var k = Registry.CurrentUser.CreateSubKey(RunKey);
        if (enabled) k.SetValue(Name, $"\"{Environment.ProcessPath}\"");
        else if (k.GetValue(Name) != null) k.DeleteValue(Name);
    }

    /// Builds before the rename registered themselves as "OpenUsage" → "...\OpenUsage.exe". That entry is
    /// handed over to this app, so launch at login stays on and doesn't start the old copy.
    public static void MigrateLegacy()
    {
        const string legacy = "OpenUsage";
        using var k = Registry.CurrentUser.OpenSubKey(RunKey, writable: true);
        if (k?.GetValue(legacy) is not string old
            || !string.Equals(Path.GetFileName(old.Trim().Trim('"')), "OpenUsage.exe", StringComparison.OrdinalIgnoreCase)) return;
        k.DeleteValue(legacy);
        k.SetValue(Name, $"\"{Environment.ProcessPath}\"");
    }
}

/// Privacy mode: keeps the panel out of screenshots and screen shares (WDA_EXCLUDEFROMCAPTURE).
public static class ScreenCapture
{
    private const uint WdaNone = 0, WdaExcludeFromCapture = 0x11;

    public static void Exclude(Window window, bool exclude)
    {
        var hwnd = new WindowInteropHelper(window).Handle;
        if (hwnd == IntPtr.Zero) return;
        if (!SetWindowDisplayAffinity(hwnd, exclude ? WdaExcludeFromCapture : WdaNone))
            AppLog.Warn("could not change the panel's screen-capture setting");
    }

    [DllImport("user32.dll", SetLastError = true)] private static extern bool SetWindowDisplayAffinity(IntPtr hWnd, uint affinity);
}

/// Windows 11 draws the panel's rounded corners, border and shadow itself (DWM), so the panel can be an
/// ordinary opaque window instead of a per-pixel-transparent layered one, which costs a full extra
/// bitmap of memory and forces a slower composition path. Returns false before Windows 11.
public static class DwmFrame
{
    private const int DwmwaWindowCornerPreference = 33, DwmwaBorderColor = 34, DwmwcpRound = 2;

    public static bool Supported => Environment.OSVersion.Version.Build >= 22000;

    public static bool Apply(Window window, System.Windows.Media.Color border)
    {
        var hwnd = new WindowInteropHelper(window).Handle;
        if (hwnd == IntPtr.Zero || !Supported) return false;
        var round = DwmwcpRound;
        var color = border.R | border.G << 8 | border.B << 16; // COLORREF
        return DwmSetWindowAttribute(hwnd, DwmwaWindowCornerPreference, ref round, sizeof(int)) == 0
            & DwmSetWindowAttribute(hwnd, DwmwaBorderColor, ref color, sizeof(int)) == 0;
    }

    [DllImport("dwmapi.dll")] private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);
}

/// Terminal helper: adds the folder holding trayquota.exe to the user's PATH.
public static class TerminalHelper
{
    public static string CliFolder => Path.Combine(AppContext.BaseDirectory, "cli");
    public static bool IsAvailable => File.Exists(Path.Combine(CliFolder, "trayquota.exe"));

    public static bool IsInstalled =>
        (Environment.GetEnvironmentVariable("Path", EnvironmentVariableTarget.User) ?? "")
            .Split(';', StringSplitOptions.RemoveEmptyEntries).Any(p => SamePath(p, CliFolder));

    public static void Install()
    {
        var path = Environment.GetEnvironmentVariable("Path", EnvironmentVariableTarget.User) ?? "";
        if (IsInstalled) return;
        Environment.SetEnvironmentVariable("Path", string.IsNullOrEmpty(path) ? CliFolder : path.TrimEnd(';') + ";" + CliFolder, EnvironmentVariableTarget.User);
    }

    public static void Uninstall()
    {
        var parts = (Environment.GetEnvironmentVariable("Path", EnvironmentVariableTarget.User) ?? "")
            .Split(';', StringSplitOptions.RemoveEmptyEntries).Where(p => !SamePath(p, CliFolder));
        Environment.SetEnvironmentVariable("Path", string.Join(";", parts), EnvironmentVariableTarget.User);
    }

    private static bool SamePath(string a, string b) =>
        string.Equals(Path.TrimEndingDirectorySeparator(a.Trim()), Path.TrimEndingDirectorySeparator(b), StringComparison.OrdinalIgnoreCase);
}

public static class SystemTheme
{
    public static bool AppsUseDark
    {
        get
        {
            using var k = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            return k?.GetValue("AppsUseLightTheme") is int v && v == 0;
        }
    }

    public static bool Uses24Hour =>
        System.Globalization.CultureInfo.CurrentCulture.DateTimeFormat.ShortTimePattern.Contains('H');
}
