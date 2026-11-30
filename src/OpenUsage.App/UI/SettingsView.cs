using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using OpenUsage.App.Platform;
using OpenUsage.Core;
using OpenUsage.Core.Dashboard;
using OpenUsage.Core.Storage;

namespace OpenUsage.App.UI;

/// Settings: General, Display, Alerts, Advanced (port of docs/settings.md, Windows equivalents).
public static class SettingsView
{
    private enum Tab { General, Display, Alerts, Advanced }
    private static Tab _tab = Tab.General;

    public static UIElement Build(AppHost host, PanelWindow panel)
    {
        var s = new StackPanel();
        s.Children.Add(Ui.Segmented([(Tab.General, "General"), (Tab.Display, "Display"), (Tab.Alerts, "Alerts"), (Tab.Advanced, "Advanced")], _tab,
            t => { _tab = t; panel.Render(); }));
        s.Children.Add(new Border { Height = 6 });
        var v = host.Settings.Value;
        void Set(Func<AppSettings, AppSettings> f) => host.Settings.Update(f);
        switch (_tab)
        {
            case Tab.General:
                s.Children.Add(Ui.Header("General"));
                s.Children.Add(Ui.Card(Ui.Stack(
                    Ui.Toggle("Launch at Login", Autostart.IsEnabled, on => { Autostart.Set(on); Set(x => x with { LaunchAtLogin = on }); }),
                    Line("Default Tab", Ui.Choice([(DefaultTab.Priority, "Priority"), (DefaultTab.AllUsage, "All Usage")], v.DefaultTab, t => Set(x => x with { DefaultTab = t }))),
                    Line("Global Shortcut", ShortcutBox(host)),
                    host.HotKeyFailed && v.GlobalShortcut.Length > 0 ? Ui.Text("Another app already uses this shortcut.", 11.5, Palette.Amber) : new Border())));
                s.Children.Add(Ui.Header("Appearance"));
                s.Children.Add(Ui.Card(Ui.Stack(
                    Line("Theme", Ui.Choice([(ThemeSetting.System, "System"), (ThemeSetting.Light, "Light"), (ThemeSetting.Dark, "Dark")], v.Theme, t => Set(x => x with { Theme = t }))),
                    Line("Time Format", Ui.Choice([(TimeFormat.Auto, "Auto"), (TimeFormat.H12, "12-hour"), (TimeFormat.H24, "24-hour")], v.TimeFormat, t => Set(x => x with { TimeFormat = t }))))));
                break;
            case Tab.Display:
                s.Children.Add(Ui.Header("Tray Icon"));
                s.Children.Add(Ui.Card(Ui.Stack(
                    Line("Max Items in Tray", Ui.Choice(Enumerable.Range(0, 6).Select(n => (n, n == 0 ? "App Icon Only" : $"Up to {n}")).ToList(), v.MaxTrayItems, n => Set(x => x with { MaxTrayItems = n }))),
                    Ui.Toggle("Always Show in Tray", v.AlwaysShowInTray, on => Set(x => x with { AlwaysShowInTray = on })),
                    Ui.Secondary("The icon shows the most urgent limit's % left; hover it for the list."))));
                s.Children.Add(Ui.Header("Usage Display"));
                s.Children.Add(Ui.Card(Ui.Stack(
                    Line("Show Usage As", Ui.Choice([(DisplayMode.Used, "48% used"), (DisplayMode.Remaining, "52% left")], v.ShowUsageAs, m => Set(x => x with { ShowUsageAs = m }))),
                    Line("Reset Times", Ui.Choice([(ResetDisplay.Relative, "Resets 3h 25m"), (ResetDisplay.Absolute, "Resets Wed 4:00 PM")], v.ResetTimes, m => Set(x => x with { ResetTimes = m }))),
                    Ui.Toggle("Pace Marks", v.PaceMarks, on => Set(x => x with { PaceMarks = on })))));
                s.Children.Add(Ui.Header("Thresholds"));
                s.Children.Add(Ui.Card(Ui.Stack(
                    Line("Warning", Ui.Choice(Enumerable.Range(4, 11).Select(i => (i * 5, $"{i * 5}% left")).ToList(), v.WarningPercent,
                        w => Set(x => { var l = x.Limits.WithWarning(w); return x with { WarningPercent = l.Warning, CriticalPercent = l.Critical }; }))),
                    Line("Critical", Ui.Choice(Enumerable.Range(1, 5).Select(i => (i * 5, $"{i * 5}% left")).ToList(), v.CriticalPercent,
                        c => Set(x => { var l = x.Limits.WithCritical(c); return x with { WarningPercent = l.Warning, CriticalPercent = l.Critical }; }))))));
                break;
            case Tab.Alerts:
                s.Children.Add(Ui.Header("Alerts"));
                var grid = new StackPanel();
                grid.Children.Add(Ui.Row(Ui.Secondary(""), Ui.Stack(Orientation.Horizontal, Col("Priority"), Col("Notify"))));
                grid.Children.Add(Alert("Warning", "Drops to the Warning threshold", v.WarningAlert, null, a => Set(x => x with { WarningAlert = a })));
                grid.Children.Add(Alert("Critical", "Drops to the Critical threshold", v.CriticalAlert, null, a => Set(x => x with { CriticalAlert = a })));
                grid.Children.Add(Alert("Burning Fast", "Would run out before it resets", v.BurningFastAlert, true, a => Set(x => x with { BurningFastAlert = a })));
                grid.Children.Add(Alert("Use It or Lose It", "Over 50% left a day before its reset", v.UseItOrLoseItAlert, true, a => Set(x => x with { UseItOrLoseItAlert = a })));
                s.Children.Add(Ui.Card(grid));
                s.Children.Add(Ui.Secondary("Notifications appear as Windows notifications from the tray icon, once per reset window."));
                break;
            case Tab.Advanced:
                s.Children.Add(Ui.Header("Privacy"));
                s.Children.Add(Ui.Card(Ui.Stack(
                    Ui.Toggle("Privacy Mode", v.PrivacyMode, on => Set(x => x with { PrivacyMode = on })),
                    Ui.Secondary("Keeps the panel out of screenshots, recordings and screen shares."))));
                s.Children.Add(Ui.Header("Command Line"));
                var cli = new StackPanel();
                if (!TerminalHelper.IsAvailable) cli.Children.Add(Ui.Secondary("Unavailable: cli\\openusage.exe is missing next to OpenUsage.exe."));
                else if (TerminalHelper.IsInstalled)
                    cli.Children.Add(Ui.Row(Ui.Text("openusage is on your PATH", 12.5), Ui.Button("Uninstall", () => { TerminalHelper.Uninstall(); panel.Render(); })));
                else
                    cli.Children.Add(Ui.Row(Ui.Text("Add openusage to your PATH", 12.5), Ui.Button("Install…", () => { TerminalHelper.Install(); panel.Render(); })));
                cli.Children.Add(Ui.Secondary("New terminals pick it up. Run openusage --help."));
                s.Children.Add(Ui.Card(cli));
                s.Children.Add(Ui.Header("Network"));
                var proxy = Ui.Input(v.Proxy, "socks5://127.0.0.1:1080 or http://host:port");
                var apply = Ui.Button("Apply", () => Set(x => x with { Proxy = proxy.Text.Trim() }));
                apply.Margin = new Thickness(6, 0, 0, 0);
                s.Children.Add(Ui.Card(Ui.Stack(Ui.Secondary("Proxy (empty = direct)"), Ui.Row(proxy, apply, new Thickness(0, 4, 0, 0)))));
                s.Children.Add(Ui.Header("Logs"));
                s.Children.Add(Ui.Card(Ui.Stack(
                    Line("Log Level", Ui.Choice([(LogLevel.Error, "Error"), (LogLevel.Warn, "Warning"), (LogLevel.Info, "Info"), (LogLevel.Debug, "Debug")], v.LogLevel, l => Set(x => x with { LogLevel = l }))),
                    Ui.Button("Open Log Folder", () => Process.Start(new ProcessStartInfo(AppPaths.Logs) { UseShellExecute = true })))));
                s.Children.Add(Ui.Secondary($"OpenUsage for Windows {typeof(SettingsView).Assembly.GetName().Version?.ToString(3)} · data in {AppPaths.Root}"));
                break;
        }
        return s;
    }

    private static TextBlock Col(string t) { var x = Ui.Secondary(t, 11); x.Width = 58; x.TextAlignment = TextAlignment.Center; return x; }

    private static Grid Line(string label, FrameworkElement control)
    {
        control.Margin = new Thickness(0, 3, 0, 3);
        return Ui.Row(Ui.Text(label, 12.5), control);
    }

    private static UIElement Alert(string title, string info, AlertSetting value, bool? priorityEditable, Action<AlertSetting> onChange)
    {
        var p = new CheckBox { IsChecked = priorityEditable == null || value.Priority, IsEnabled = priorityEditable == true, Width = 58, HorizontalContentAlignment = HorizontalAlignment.Center, Padding = new Thickness(20, 0, 0, 0) };
        var n = new CheckBox { IsChecked = value.Notify, Width = 58, Padding = new Thickness(20, 0, 0, 0) };
        Ui.AutomationName(p, $"{title} Priority");
        Ui.AutomationName(n, $"{title} Notify");
        p.Click += (_, _) => onChange(value with { Priority = p.IsChecked == true });
        n.Click += (_, _) => onChange(value with { Notify = n.IsChecked == true });
        var left = Ui.Stack(Ui.Text(title, 12.5), Ui.Secondary(info, 11));
        return Ui.Row(left, Ui.Stack(Orientation.Horizontal, p, n), new Thickness(0, 4, 0, 4));
    }

    /// Click, then press the keys; Backspace clears.
    private static TextBox ShortcutBox(AppHost host)
    {
        var box = Ui.Input(host.Settings.Value.GlobalShortcut, "Click and press a shortcut");
        box.IsReadOnly = true;
        box.MinWidth = 140;
        box.PreviewKeyDown += (_, e) =>
        {
            var key = e.Key == Key.System ? e.SystemKey : e.Key;
            e.Handled = true;
            if (key is Key.Back or Key.Delete) { host.Settings.Update(x => x with { GlobalShortcut = "" }); return; }
            if (key is Key.LeftCtrl or Key.RightCtrl or Key.LeftAlt or Key.RightAlt or Key.LeftShift or Key.RightShift or Key.LWin or Key.RWin or Key.Escape or Key.Tab) return;
            if (Keyboard.Modifiers == ModifierKeys.None) return;
            var text = GlobalHotKey.Format(Keyboard.Modifiers, key);
            host.Settings.Update(x => x with { GlobalShortcut = text });
        };
        return box;
    }
}
