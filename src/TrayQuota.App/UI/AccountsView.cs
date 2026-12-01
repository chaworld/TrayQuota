using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using TrayQuota.Core;
using TrayQuota.Core.Models;
using TrayQuota.Core.Net;
using TrayQuota.Core.Providers;

namespace TrayQuota.App.UI;

/// The Accounts screen and an account's page.
public static class AccountsView
{
    public static UIElement Build(AppHost host, PanelWindow panel)
    {
        var s = new StackPanel();
        var accounts = host.Accounts.Accounts;
        if (accounts.Count > 0)
        {
            var kinds = accounts.Select(a => a.Kind).Distinct().ToList();
            foreach (var kind in kinds)
            {
                var list = new StackPanel();
                var order = new StackPanel { Orientation = Orientation.Horizontal };
                if (kinds.Count > 1)
                {
                    order.Children.Add(Ui.Icon("", () => host.Accounts.MoveProvider(kind, -1), $"將 {kind.DisplayName()} 上移"));
                    order.Children.Add(Ui.Icon("", () => host.Accounts.MoveProvider(kind, 1), $"將 {kind.DisplayName()} 下移"));
                }
                list.Children.Add(Ui.Row(Ui.Text(kind.DisplayName(), 13.5, weight: FontWeights.SemiBold), order, new Thickness(0, 0, 0, 4)));
                var mine = accounts.Where(a => a.Kind == kind).ToList();
                foreach (var a in mine)
                {
                    var problem = host.Engine.Problem(a.CardId);
                    var name = Ui.Stack(Ui.Text(string.IsNullOrEmpty(a.Label) ? kind.DisplayName() : a.Label, 12.5),
                        Ui.Secondary(problem ?? AuthText(a)));
                    if (problem != null) ((TextBlock)name.Children[1]).Foreground = Ui.B(Palette.Amber);
                    var buttons = new StackPanel { Orientation = Orientation.Horizontal };
                    if (mine.Count > 1)
                    {
                        buttons.Children.Add(Ui.Icon("", () => host.Accounts.Move(a.Id, -1), "上移"));
                        buttons.Children.Add(Ui.Icon("", () => host.Accounts.Move(a.Id, 1), "下移"));
                    }
                    buttons.Children.Add(Ui.Icon("", () => panel.OpenAccount(a), "開啟"));
                    var row = Ui.Row(name, buttons, new Thickness(0, 3, 0, 3));
                    row.Background = System.Windows.Media.Brushes.Transparent;
                    row.MouseLeftButtonUp += (_, _) => panel.OpenAccount(a);
                    row.Cursor = System.Windows.Input.Cursors.Hand;
                    list.Children.Add(row);
                }
                s.Children.Add(Ui.Card(list));
            }
        }
        s.Children.Add(Ui.Header("新增帳號"));
        s.Children.Add(Ui.Card(ProviderPicker(host, panel)));
        return s;
    }

    private static string AuthText(Account a) => a.AuthMethod switch
    {
        AuthMethod.ApiKey => "API 金鑰",
        AuthMethod.OrganizationToken => $"組織 {a.Organization}",
        _ => a.Domain is { } d ? $"已登入 · {d}" : "已登入",
    };

    private static UIElement ProviderPicker(AppHost host, PanelWindow panel)
    {
        var wrap = new WrapPanel();
        var options = Enum.GetValues<ProviderKind>().Select(k => (k, LoginVariant.Default, k.DisplayName())).ToList();
        options.Insert(options.FindIndex(o => o.k == ProviderKind.Copilot) + 1, (ProviderKind.Copilot, LoginVariant.CopilotOrganization, "Copilot 組織"));
        foreach (var (kind, variant, label) in options)
        {
            var b = Ui.Button(label, () => panel.StartAdding(new AddAccountView(host, panel, kind, variant, null)));
            b.Margin = new Thickness(0, 0, 6, 6);
            wrap.Children.Add(b);
        }
        if (host.IsDemo)
            return Ui.Stack(Ui.Secondary("示範模式:登入資料只保留到結束程式為止。"), new Border { Height = 6 }, wrap);
        return wrap;
    }

    public static UIElement Detail(AppHost host, PanelWindow panel, Account account)
    {
        var s = new StackPanel();
        var snapshot = host.Engine.Snapshot(account.CardId);
        var problem = host.Engine.Problem(account.CardId);

        var name = Ui.Input(account.Label, "帳號名稱");
        var save = Ui.Button("重新命名", () => host.Rename(account, name.Text));
        name.KeyDown += (_, e) => { if (e.Key == System.Windows.Input.Key.Enter) host.Rename(account, name.Text); };
        var info = Ui.Stack(
            Ui.Secondary("名稱"),
            Ui.Row(name, save),
            new Border { Height = 8 },
            Ui.Row(Ui.Secondary("服務"), Ui.Text(account.Kind.DisplayName(), 12.5)),
            Ui.Row(Ui.Secondary("登入方式"), Ui.Text(AuthText(account), 12.5)),
            Ui.Row(Ui.Secondary("方案"), Ui.Text(Zh.T(snapshot?.Plan ?? "—"), 12.5)),
            Ui.Row(Ui.Secondary("最後更新"), Ui.Text(snapshot is { } sn ? Core.Dashboard.Formatters.DateAndTime(sn.RefreshedAt) : "從未", 12.5)),
            Ui.Row(Ui.Secondary("帳號 ID"), Ui.Text(account.CardId, 12)));
        save.Margin = new Thickness(6, 0, 0, 0);
        s.Children.Add(Ui.Card(info));
        if (problem != null)
            s.Children.Add(Ui.Card(new TextBlock { Text = problem, Foreground = Ui.B(Palette.Amber), TextWrapping = TextWrapping.Wrap, FontSize = 12 }));

        // Hide or pin each metric.
        var descriptors = host.Engine.Runtime(account.CardId)?.Provider.Descriptors(account) ?? [];
        var metrics = new StackPanel();
        foreach (var d in host.Layout.Ordered(account.CardId, descriptors))
        {
            var id = $"{account.CardId}.{d.Key}";
            var hasData = snapshot?.Line(d.Label) != null || d.IsTimeRange;
            var label = Ui.Text(Zh.T(d.Title) + (hasData ? "" : "(未回報)"), 12.5, hasData ? Ui.P.Text : Ui.P.Secondary);
            var shown = Ui.Toggle("顯示", !host.Layout.IsHidden(id), v => host.Layout.SetHidden(id, !v));
            var pin = Ui.Toggle("釘選", host.Layout.IsPinned(id), v => host.Layout.SetPinned(id, v));
            pin.Margin = new Thickness(10, 4, 0, 4);
            var right = Ui.Stack(Orientation.Horizontal, shown, pin,
                Ui.Icon("", () => host.Layout.MoveMetric(account.CardId, descriptors, d.Key, -1), "上移"),
                Ui.Icon("", () => host.Layout.MoveMetric(account.CardId, descriptors, d.Key, 1), "下移"));
            metrics.Children.Add(Ui.Row(label, right));
        }
        if (metrics.Children.Count > 0)
        {
            s.Children.Add(Ui.Header("指標"));
            s.Children.Add(Ui.Card(metrics));
        }

        var actions = new WrapPanel();
        void Add(Button b) { b.Margin = new Thickness(0, 0, 6, 6); actions.Children.Add(b); }
        Add(Ui.Button("重新整理", () => _ = host.RefreshAsync(account.CardId, force: true)));
        var variant = account.Organization != null ? LoginVariant.CopilotOrganization : LoginVariant.Default;
        Add(Ui.Button(account.AuthMethod == AuthMethod.OAuth ? "重新登入" : "更換金鑰",
            () => panel.StartAdding(new AddAccountView(host, panel, account.Kind, variant, account))));
        foreach (var link in account.Kind.Links())
            Add(Ui.Button(link.Label, () => BrowserLauncher.Open(link.Url)));
        var confirm = false;
        Button? remove = null;
        remove = Ui.Button("移除帳號…", () =>
        {
            if (!confirm)
            {
                confirm = true;
                ((TextBlock)remove!.Content).Text = "再按一次確認移除";
                return;
            }
            host.RemoveAccount(account);
            panel.Back();
        }, danger: true);
        Add(remove);
        s.Children.Add(Ui.Header("操作"));
        s.Children.Add(Ui.Card(actions));
        return s;
    }
}

/// The add-account and sign-in-again flow: drives a provider login through ILoginUi.
public sealed class AddAccountView : ILoginUi
{
    private readonly AppHost _host;
    private readonly PanelWindow _panel;
    private readonly ProviderKind _kind;
    private readonly LoginVariant _variant;
    private readonly Account? _replacing;
    private readonly CancellationTokenSource _cts = new();
    private readonly Dispatcher _ui = Dispatcher.CurrentDispatcher;
    private Func<UIElement> _state;
    private TaskCompletionSource<string>? _pasted;
    private TaskCompletionSource<string?>? _text;

    public bool IsBusy { get; private set; }

    public AddAccountView(AppHost host, PanelWindow panel, ProviderKind kind, LoginVariant variant, Account? replacing)
    {
        _host = host;
        _panel = panel;
        _kind = kind;
        _variant = variant;
        _replacing = replacing;
        _state = Working;
        _ = RunAsync();
    }

    private string Name => _variant == LoginVariant.CopilotOrganization ? "Copilot 組織" : _kind.DisplayName();

    public UIElement View() => _state();

    public void Cancel() { if (IsBusy) _cts.Cancel(); }

    private async Task RunAsync()
    {
        IsBusy = true;
        try
        {
            var login = ProviderCatalog.Login(_kind, _host.Http, _variant);
            AppLog.Info($"{_kind.Id()} sign-in started");
            var result = await login.LoginAsync(this, _cts.Token);
            AppLog.Info($"{_kind.Id()} sign-in succeeded");
            IsBusy = false;
            await _ui.InvokeAsync(() =>
            {
                if (_replacing != null) { _host.ReplaceCredential(_replacing, result); _panel.OpenAccount(_replacing); }
                else { var a = _host.AddAccount(_kind, result); _panel.OpenAccount(a); }
            });
        }
        catch (Exception e) when (e is OperationCanceledException || (e is LoginException && e.Message == LoginException.Cancelled().Message))
        {
            IsBusy = false;
            AppLog.Info($"{_kind.Id()} sign-in cancelled");
        }
        catch (Exception e)
        {
            IsBusy = false;
            var message = e is LoginException or ProviderException ? Zh.T(e.Message) : "登入失敗,請再試一次。";
            // Login and provider messages are our own fixed strings (status codes, OAuth error codes), never tokens.
            // Anything else may quote a request or a response, so only its type is logged.
            AppLog.Error(e is LoginException or ProviderException
                ? $"{_kind.Id()} sign-in failed: {e.Message}"
                : $"{_kind.Id()} sign-in failed: {e.GetType().Name}");
            Show(() => Failed(message));
        }
    }

    private void Show(Func<UIElement> state) => _ui.InvokeAsync(() => { _state = state; _panel.Render(); });

    private UIElement Working() => Ui.Card(Ui.Stack(Ui.Text($"正在登入 {Name}…", 13, weight: FontWeights.Medium)));

    private UIElement Failed(string message) => Ui.Card(Ui.Stack(
        Ui.Text("登入失敗", 13, weight: FontWeights.SemiBold),
        new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap, Foreground = Ui.B(Palette.Amber), FontSize = 12, Margin = new Thickness(0, 4, 0, 8) },
        Ui.Stack(Orientation.Horizontal,
            Ui.Button("重試", () => _panel.StartAdding(new AddAccountView(_host, _panel, _kind, _variant, _replacing)), primary: true),
            new Border { Width = 6 },
            Ui.Button("取消", _panel.Back))));

    public Task ShowBrowserAsync(Uri url, bool acceptsPastedCode)
    {
        Show(() =>
        {
            var s = Ui.Stack(
                Ui.Text("請在瀏覽器中繼續", 13, weight: FontWeights.SemiBold),
                new TextBlock { Text = $"請在剛開啟的瀏覽器視窗登入 {Name},完成後 TrayQuota 會自動接手。", TextWrapping = TextWrapping.Wrap, FontSize = 12, Foreground = Ui.B(Ui.P.Secondary), Margin = new Thickness(0, 4, 0, 8) });
            if (acceptsPastedCode)
            {
                var code = Ui.Input("", "貼上頁面顯示的代碼");
                var submit = Ui.Button("送出代碼", () => { if (!string.IsNullOrWhiteSpace(code.Text)) _pasted?.TrySetResult(code.Text.Trim()); }, primary: true);
                submit.Margin = new Thickness(6, 0, 0, 0);
                s.Children.Add(Ui.Secondary("如果頁面改為顯示一組代碼,請貼在這裡:"));
                s.Children.Add(Ui.Row(code, submit, new Thickness(0, 4, 0, 8)));
            }
            s.Children.Add(Ui.Stack(Orientation.Horizontal,
                Ui.Button("重新開啟瀏覽器", () => BrowserLauncher.Open(url)), new Border { Width = 6 }, Ui.Button("取消", _panel.Back)));
            return Ui.Card(s);
        });
        return Task.CompletedTask;
    }

    public Task ShowDeviceCodeAsync(string userCode, Uri verificationUrl)
    {
        Show(() => Ui.Card(Ui.Stack(
            Ui.Text("請輸入這組代碼", 13, weight: FontWeights.SemiBold),
            new TextBlock { Text = userCode, FontSize = 26, FontWeight = FontWeights.Bold, FontFamily = new System.Windows.Media.FontFamily("Cascadia Mono, Consolas"), Foreground = Ui.B(Ui.P.Text), Margin = new Thickness(0, 6, 0, 6) },
            new TextBlock { Text = $"開啟 {verificationUrl.Host} 並輸入代碼,即可登入 {Name}。", TextWrapping = TextWrapping.Wrap, FontSize = 12, Foreground = Ui.B(Ui.P.Secondary), Margin = new Thickness(0, 0, 0, 8) },
            Ui.Stack(Orientation.Horizontal,
                Ui.Button("複製代碼", () => { try { Clipboard.SetText(userCode); } catch (System.Runtime.InteropServices.ExternalException) { } }),
                new Border { Width = 6 },
                Ui.Button("開啟瀏覽器", () => BrowserLauncher.Open(verificationUrl), primary: true),
                new Border { Width = 6 },
                Ui.Button("取消", _panel.Back)))));
        return Task.CompletedTask;
    }

    public Task<string> NextPastedCodeAsync(CancellationToken ct)
    {
        var tcs = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        _pasted = tcs;
        ct.Register(() => tcs.TrySetCanceled(ct));
        return tcs.Task;
    }

    public Task<string?> AskTextAsync(string title, string hint, bool secret, CancellationToken ct)
    {
        var tcs = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        _text = tcs;
        ct.Register(() => tcs.TrySetCanceled(ct));
        Show(() =>
        {
            Control input;
            Func<string> read;
            if (secret)
            {
                var pb = new PasswordBox { FontSize = 12.5, Padding = new Thickness(6, 4, 6, 4), Background = Ui.B(Ui.P.Hover), Foreground = Ui.B(Ui.P.Text), BorderBrush = Ui.B(Ui.P.Separator) };
                Ui.AutomationName(pb, hint);
                input = pb;
                read = () => pb.Password;
            }
            else
            {
                var tb = Ui.Input("", Zh.T(hint));
                input = tb;
                read = () => tb.Text;
            }
            void Submit() { var v = read().Trim(); if (v.Length > 0) { Show(Working); tcs.TrySetResult(v); } }
            input.KeyDown += (_, e) => { if (e.Key == System.Windows.Input.Key.Enter) Submit(); };
            input.Loaded += (_, _) => input.Focus();
            var s = Ui.Stack(
                Ui.Text(Zh.T(title), 13, weight: FontWeights.SemiBold),
                new TextBlock { Text = Zh.T(hint), TextWrapping = TextWrapping.Wrap, FontSize = 12, Foreground = Ui.B(Ui.P.Secondary), Margin = new Thickness(0, 4, 0, 6) },
                input,
                new Border { Height = 8 },
                Ui.Stack(Orientation.Horizontal,
                    Ui.Button("繼續", Submit, primary: true),
                    new Border { Width = 6 },
                    Ui.Button("取消", () => { tcs.TrySetResult(null); _panel.Back(); })));
            if (_kind.KeyPage() is { } page && secret)
                s.Children.Insert(2, DashboardViews.Link($"到 {page.Host} 取得金鑰", () => BrowserLauncher.Open(page)));
            return Ui.Card(s);
        });
        return tcs.Task;
    }
}
