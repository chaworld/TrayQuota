using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using OpenUsage.App.Platform;
using OpenUsage.Core.Models;
using OpenUsage.Core.Storage;
using WinForms = System.Windows.Forms;

namespace OpenUsage.App.UI;

public enum Screen { Dashboard, Accounts, AccountDetail, AddAccount, Settings }

/// The popover: a borderless panel above the tray that hides when it loses focus.
public sealed class PanelWindow : Window
{
    private readonly AppHost _host;
    private readonly Border _frame = new();
    private readonly DockPanel _root = new() { LastChildFill = true };
    private readonly ContentControl _header = new();
    private readonly ScrollViewer _scroll = new() { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
    private readonly ContentControl _footer = new();
    private DefaultTab _tab;
    private Screen _screen = Screen.Dashboard;
    private Account? _detail;
    private AddAccountView? _adding;
    private DateTime _hiddenAt;
    private double _offset;
    private bool _opening;
    private Point? _dragged; // where the user dragged the panel to; it reopens there

    public PanelWindow(AppHost host)
    {
        _host = host;
        _tab = host.Settings.Value.DefaultTab;
        Title = "OpenUsage";
        Width = 380;
        Height = 620;
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        Topmost = true;
        FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI");
        DockPanel.SetDock(_header, Dock.Top);
        DockPanel.SetDock(_footer, Dock.Bottom);
        _root.Children.Add(_header);
        _root.Children.Add(_footer);
        _root.Children.Add(_scroll);
        _frame.Child = _root;
        // Opaque window: Windows 11 rounds the corners and draws the border (DwmFrame); older Windows gets a 1px border.
        _frame.BorderThickness = new Thickness(DwmFrame.Supported ? 0 : 1);
        Content = _frame;
        // A panel kept open (--stay, or a sign-in waiting on the browser) drops below other windows when it
        // loses focus, so the browser and everything else stay usable; it comes back on top when activated.
        Deactivated += (_, _) => { if (!StaysOpen && (_adding == null || !_adding.IsBusy)) HidePanel(); else Topmost = false; };
        Activated += (_, _) => Topmost = true;
        PreviewKeyDown += OnKey;
        SourceInitialized += (_, _) => { ScreenCapture.Exclude(this, _host.Settings.Value.PrivacyMode); DwmFrame.Apply(this, Ui.P.Separator); };
        host.Updated += () => { if (IsVisible) Render(); };
        ApplyTheme();
    }

    public void ApplyTheme()
    {
        Ui.P = _host.IsDark ? Palette.Dark : Palette.Light;
        _frame.Background = Background = Ui.B(Ui.P.Background);
        _frame.BorderBrush = Ui.B(Ui.P.Separator);
        if (IsLoaded) { ScreenCapture.Exclude(this, _host.Settings.Value.PrivacyMode); DwmFrame.Apply(this, Ui.P.Separator); }
        Render();
    }

    public void Toggle()
    {
        // A click on the tray icon deactivates the panel first; don't reopen it from that same click.
        if (IsVisible && !Topmost) { Topmost = true; Activate(); return; }
        if (IsVisible) { HidePanel(); return; }
        if ((DateTime.UtcNow - _hiddenAt).TotalMilliseconds < 250) return;
        ShowPanel();
    }

    public void ShowScreen(Screen screen)
    {
        _screen = screen;
        if (!IsVisible) ShowPanel(); else Render();
    }

    private void ShowPanel()
    {
        var cursor = WinForms.Cursor.Position;
        var dpi = VisualTreeHelper.GetDpi(this).DpiScaleX;
        // The work area of the monitor the panel opens on: where it was dragged to, else under the cursor.
        var anchor = _dragged is { } d ? new System.Drawing.Point((int)((d.X + Width / 2) * dpi), (int)((d.Y + 20) * dpi)) : cursor;
        var wa = WinForms.Screen.FromPoint(anchor).WorkingArea;
        var area = new Rect(wa.Left / dpi, wa.Top / dpi, wa.Width / dpi, wa.Height / dpi);
        var x = _dragged?.X ?? cursor.X / dpi - Width / 2;
        Left = Math.Clamp(x, area.Left + 8, Math.Max(area.Left + 8, area.Right - Width - 8));
        Top = _dragged is { } p ? Math.Clamp(p.Y, area.Top, Math.Max(area.Top, area.Bottom - Height))
            : cursor.Y / dpi < area.Top + area.Height / 2 ? area.Top + 8 : area.Bottom - Height - 8;
        _opening = true;
        Render();
        _opening = false;
        Show();
        Activate();
        _ = _host.RefreshAllAsync(force: false);
    }

    private void HidePanel()
    {
        // Before Hide(): it can raise Deactivated and re-enter here after the content is gone.
        if (_scroll.Content != null) _offset = _scroll.VerticalOffset;
        Hide();
        _hiddenAt = DateTime.UtcNow;
        if (_screen is Screen.AccountDetail or Screen.AddAccount) { _screen = Screen.Accounts; _adding?.Cancel(); _adding = null; }
        // Nothing is drawn while hidden: drop the visual tree (Render rebuilds it on show) and trim.
        _header.Content = _scroll.Content = _footer.Content = null;
        _host.Trim.Soon();
    }

    private void OnKey(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            if (_screen == Screen.Dashboard) HidePanel(); else Back();
            e.Handled = true;
        }
        else if (e.Key == Key.R && Keyboard.Modifiers == ModifierKeys.Control) { _ = _host.RefreshAllAsync(force: true); e.Handled = true; }
        else if (e.Key == Key.OemComma && Keyboard.Modifiers == ModifierKeys.Control) { ShowScreen(Screen.Settings); e.Handled = true; }
        else if (e.Key == Key.Q && Keyboard.Modifiers == ModifierKeys.Control) { _host.Quit(); e.Handled = true; }
    }

    public void Back()
    {
        _screen = _screen switch
        {
            Screen.AccountDetail or Screen.AddAccount => Screen.Accounts,
            _ => Screen.Dashboard,
        };
        _adding?.Cancel();
        _adding = null;
        Render();
    }

    /// --stay: the panel doesn't hide when it loses focus (demos, screenshots).
    public bool StaysOpen { get; set; }

    public void ShowTab(DefaultTab tab) { _tab = tab; _screen = Screen.Dashboard; Render(); }

    public void OpenAccount(Account account) { _detail = account; _screen = Screen.AccountDetail; Render(); }

    public void StartAdding(AddAccountView view) { if (_adding != view) _adding?.Cancel(); _adding = view;_screen = Screen.AddAccount; Render(); }

    public void Render()
    {
        // Hidden: nothing to draw (theme changes, startup); ShowPanel renders right before showing.
        if (!IsVisible && !_opening) return;
        var offset = _scroll.Content == null ? _offset : _scroll.VerticalOffset;
        _header.Content = Header();
        var body = _screen switch
        {
            Screen.Accounts => AccountsView.Build(_host, this),
            Screen.AccountDetail when _detail != null && _host.Accounts.Accounts.FirstOrDefault(a => a.Id == _detail.Id) is { } a => AccountsView.Detail(_host, this, a),
            Screen.AddAccount when _adding != null => _adding.View(),
            Screen.Settings => SettingsView.Build(_host, this),
            _ => _tab == DefaultTab.Priority ? DashboardViews.Priority(_host, this) : DashboardViews.AllUsage(_host, this),
        };
        if (_screen is Screen.AccountDetail or Screen.AddAccount && body is null) _screen = Screen.Accounts;
        _scroll.Content = new Border { Padding = new Thickness(12, 4, 12, 12), Child = body ?? AccountsView.Build(_host, this) };
        _scroll.ScrollToVerticalOffset(offset);
        _footer.Content = Footer();
    }

    private UIElement Header()
    {
        var right = new StackPanel { Orientation = Orientation.Horizontal };
        UIElement left;
        if (_screen == Screen.Dashboard)
        {
            left = Ui.Segmented([(DefaultTab.Priority, "優先"), (DefaultTab.AllUsage, "全部用量")], _tab, t => { _tab = t; Render(); });
            var refreshing = _host.Engine.Accounts.Any(a => _host.Engine.IsRefreshing(a.CardId));
            var refresh = Ui.Icon(refreshing ? "" : "", () => _ = _host.RefreshAllAsync(force: true), "重新整理 (Ctrl+R)");
            refresh.IsEnabled = !refreshing;
            right.Children.Add(refresh);
            right.Children.Add(Ui.Icon("", () => ShowScreen(Screen.Accounts), "帳號"));
            right.Children.Add(Ui.Icon("", () => ShowScreen(Screen.Settings), "設定 (Ctrl+,)"));
        }
        else
        {
            var title = _screen switch
            {
                Screen.Accounts => "帳號",
                Screen.AccountDetail => _detail?.FullName ?? "帳號",
                Screen.AddAccount => "新增帳號",
                _ => "設定",
            };
            left = Ui.Stack(Orientation.Horizontal, Ui.Icon("", Back, "返回 (Esc)"), Ui.Text(title, 14, weight: FontWeights.SemiBold));
        }
        // Drag the panel by its header (the buttons in it handle their own clicks).
        var header = new Border { Padding = new Thickness(10, 10, 8, 6), Child = Ui.Row(left, right), Background = Brushes.Transparent, Cursor = Cursors.SizeAll };
        header.MouseLeftButtonDown += (_, e) => { if (e.ButtonState != MouseButtonState.Pressed) return; var from = new Point(Left, Top); DragMove(); if (new Point(Left, Top) != from) _dragged = new Point(Left, Top); };
        return header;
    }

    private UIElement Footer()
    {
        var text = _host.IsDemo ? "示範資料" : _host.Engine.LastRefreshAt is { } at
            ? $"更新於 {Core.Dashboard.Formatters.ShortTime(at)}" : "";
        var quit = Ui.Button("結束", _host.Quit);
        return new Border
        {
            BorderBrush = Ui.B(Ui.P.Separator), BorderThickness = new Thickness(0, 1, 0, 0), Padding = new Thickness(12, 6, 10, 8),
            Child = Ui.Row(Ui.Secondary(text), quit),
        };
    }
}
