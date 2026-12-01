using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using TrayQuota.App.Platform;
using TrayQuota.Core;
using TrayQuota.Core.Dashboard;
using TrayQuota.Core.Net;
using TrayQuota.Core.Storage;

namespace TrayQuota.App.UI;

/// Settings: General, Display, Alerts, Advanced (port of docs/settings.md, Windows equivalents).
public static class SettingsView
{
    private enum Tab { General, Display, Alerts, Advanced }
    private static Tab _tab = Tab.General;

    public static UIElement Build(AppHost host, PanelWindow panel)
    {
        var s = new StackPanel();
        s.Children.Add(Ui.Segmented([(Tab.General, "一般"), (Tab.Display, "顯示"), (Tab.Alerts, "提醒"), (Tab.Advanced, "進階")], _tab,
            t => { _tab = t; panel.Render(); }));
        s.Children.Add(new Border { Height = 6 });
        var v = host.Settings.Value;
        void Set(Func<AppSettings, AppSettings> f) => host.Settings.Update(f);
        switch (_tab)
        {
            case Tab.General:
                s.Children.Add(Ui.Header("一般"));
                s.Children.Add(Ui.Card(Ui.Stack(
                    Ui.Toggle("登入 Windows 時啟動", Autostart.IsEnabled, on => { Autostart.Set(on); Set(x => x with { LaunchAtLogin = on }); }),
                    Line("預設分頁", Ui.Choice([(DefaultTab.Priority, "優先"), (DefaultTab.AllUsage, "全部用量")], v.DefaultTab, t => Set(x => x with { DefaultTab = t }))),
                    Line("全域快速鍵", ShortcutBox(host)),
                    host.HotKeyFailed && v.GlobalShortcut.Length > 0 ? Ui.Text("這組快速鍵已被其他程式使用。", 11.5, Palette.Amber) : new Border())));
                s.Children.Add(Ui.Header("外觀"));
                s.Children.Add(Ui.Card(Ui.Stack(
                    Line("主題", Ui.Choice([(ThemeSetting.System, "跟隨系統"), (ThemeSetting.Light, "淺色"), (ThemeSetting.Dark, "深色")], v.Theme, t => Set(x => x with { Theme = t }))),
                    Line("時間格式", Ui.Choice([(TimeFormat.Auto, "自動"), (TimeFormat.H12, "12 小時制"), (TimeFormat.H24, "24 小時制")], v.TimeFormat, t => Set(x => x with { TimeFormat = t }))))));
                break;
            case Tab.Display:
                s.Children.Add(Ui.Header("通知區域圖示"));
                s.Children.Add(Ui.Card(Ui.Stack(
                    Line("圖示提示最多顯示", Ui.Choice(Enumerable.Range(0, 6).Select(n => (n, n == 0 ? "只顯示圖示" : $"{n} 項")).ToList(), v.MaxTrayItems, n => Set(x => x with { MaxTrayItems = n }))),
                    Ui.Toggle("一律在圖示顯示剩餘 %", v.AlwaysShowInTray, on => Set(x => x with { AlwaysShowInTray = on })),
                    Ui.Secondary("圖示會顯示最急迫額度的剩餘 %,滑鼠移上去可看清單。"))));
                s.Children.Add(Ui.Header("用量顯示"));
                s.Children.Add(Ui.Card(Ui.Stack(
                    Line("用量顯示方式", Ui.Choice([(DisplayMode.Used, "已用 48%"), (DisplayMode.Remaining, "剩餘 52%")], v.ShowUsageAs, m => Set(x => x with { ShowUsageAs = m }))),
                    Line("重置時間", Ui.Choice([(ResetDisplay.Relative, "3 小時 25 分後重置"), (ResetDisplay.Absolute, "週三 下午 4:00 重置")], v.ResetTimes, m => Set(x => x with { ResetTimes = m }))),
                    Ui.Toggle("顯示進度標記", v.PaceMarks, on => Set(x => x with { PaceMarks = on })))));
                s.Children.Add(Ui.Header("門檻"));
                s.Children.Add(Ui.Card(Ui.Stack(
                    Line("偏低", Ui.Choice(Enumerable.Range(4, 11).Select(i => (i * 5, $"剩餘 {i * 5}%")).ToList(), v.WarningPercent,
                        w => Set(x => { var l = x.Limits.WithWarning(w); return x with { WarningPercent = l.Warning, CriticalPercent = l.Critical }; }))),
                    Line("嚴重", Ui.Choice(Enumerable.Range(1, 5).Select(i => (i * 5, $"剩餘 {i * 5}%")).ToList(), v.CriticalPercent,
                        c => Set(x => { var l = x.Limits.WithCritical(c); return x with { WarningPercent = l.Warning, CriticalPercent = l.Critical }; }))))));
                break;
            case Tab.Alerts:
                s.Children.Add(Ui.Header("提醒"));
                var grid = new StackPanel();
                grid.Children.Add(Ui.Row(Ui.Secondary(""), Ui.Stack(Orientation.Horizontal, Col("優先清單"), Col("通知"))));
                grid.Children.Add(Alert("額度偏低", "降到「偏低」門檻時", v.WarningAlert, null, a => Set(x => x with { WarningAlert = a })));
                grid.Children.Add(Alert("嚴重不足", "降到「嚴重」門檻時", v.CriticalAlert, null, a => Set(x => x with { CriticalAlert = a })));
                grid.Children.Add(Alert("消耗過快", "照目前速度會在重置前用完", v.BurningFastAlert, true, a => Set(x => x with { BurningFastAlert = a })));
                grid.Children.Add(Alert("快重置了,記得用", "重置前一天仍剩超過 50%", v.UseItOrLoseItAlert, true, a => Set(x => x with { UseItOrLoseItAlert = a })));
                s.Children.Add(Ui.Card(grid));
                s.Children.Add(Ui.Secondary("通知會以 Windows 通知從通知區域圖示跳出,每個重置週期只通知一次。"));
                break;
            case Tab.Advanced:
                s.Children.Add(Ui.Header("隱私"));
                s.Children.Add(Ui.Card(Ui.Stack(
                    Ui.Toggle("隱私模式", v.PrivacyMode, on => Set(x => x with { PrivacyMode = on })),
                    Ui.Secondary("截圖、錄影和分享螢幕時不會拍到面板。"))));
                s.Children.Add(Ui.Header("命令列"));
                var cli = new StackPanel();
                if (!TerminalHelper.IsAvailable) cli.Children.Add(Ui.Secondary("無法使用:TrayQuota.exe 旁邊找不到 cli\\trayquota.exe。"));
                else if (TerminalHelper.IsInstalled)
                    cli.Children.Add(Ui.Row(Ui.Text("trayquota 已加入 PATH", 12.5), Ui.Button("移除", () => { TerminalHelper.Uninstall(); panel.Render(); })));
                else
                    cli.Children.Add(Ui.Row(Ui.Text("將 trayquota 加入 PATH", 12.5), Ui.Button("安裝…", () => { TerminalHelper.Install(); panel.Render(); })));
                cli.Children.Add(Ui.Secondary("新開的終端機才會生效。可執行 trayquota --help 查看用法。"));
                s.Children.Add(Ui.Card(cli));
                s.Children.Add(Ui.Header("網路"));
                var proxy = Ui.Input(v.Proxy, "socks5://127.0.0.1:1080 或 http://主機:埠號");
                var apply = Ui.Button("套用", () =>
                {
                    var (value, hadCredentials) = ProxySetting.Sanitize(proxy.Text);
                    if (hadCredentials) proxy.Text = value;
                    Set(x => x with { Proxy = value });
                });
                apply.Margin = new Thickness(6, 0, 0, 0);
                s.Children.Add(Ui.Card(Ui.Stack(Ui.Secondary("Proxy 伺服器(留空 = 直接連線)"), Ui.Row(proxy, apply, new Thickness(0, 4, 0, 0)))));
                s.Children.Add(Ui.Header("記錄檔"));
                s.Children.Add(Ui.Card(Ui.Stack(
                    Line("記錄層級", Ui.Choice([(LogLevel.Error, "錯誤"), (LogLevel.Warn, "警告"), (LogLevel.Info, "資訊"), (LogLevel.Debug, "偵錯")], v.LogLevel, l => Set(x => x with { LogLevel = l }))),
                    Ui.Button("開啟記錄檔資料夾", () => Process.Start(new ProcessStartInfo(AppPaths.Logs) { UseShellExecute = true })))));
                s.Children.Add(Ui.Secondary($"TrayQuota {typeof(SettingsView).Assembly.GetName().Version?.ToString(3)} · 資料位置:{AppPaths.Root}"));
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
        Ui.AutomationName(p, $"{title} 優先清單");
        Ui.AutomationName(n, $"{title} 通知");
        p.Click += (_, _) => onChange(value with { Priority = p.IsChecked == true });
        n.Click += (_, _) => onChange(value with { Notify = n.IsChecked == true });
        var left = Ui.Stack(Ui.Text(title, 12.5), Ui.Secondary(info, 11));
        return Ui.Row(left, Ui.Stack(Orientation.Horizontal, p, n), new Thickness(0, 4, 0, 4));
    }

    /// Click, then press the keys; Backspace clears.
    private static TextBox ShortcutBox(AppHost host)
    {
        var box = Ui.Input(host.Settings.Value.GlobalShortcut, "點一下後按下快速鍵");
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
