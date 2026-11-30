using System.Windows;
using OpenUsage.Core;

namespace OpenUsage.App;

public partial class App : Application
{
    private Mutex? _single;
    private AppHost? _host;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        // Software rendering: the panel is small and mostly text, and skipping the Direct3D device saves ~30MB.
        System.Windows.Media.RenderOptions.ProcessRenderMode = System.Windows.Interop.RenderMode.SoftwareOnly;
        var demo = e.Args.Contains("--demo");
        _single = new Mutex(true, demo ? @"Local\OpenUsage.Windows.Demo" : @"Local\OpenUsage.Windows", out var first);
        if (!first)
        {
            MessageBox.Show("OpenUsage 已在執行中,請點選通知區域裡的圖示。", "OpenUsage");
            Shutdown();
            return;
        }
        DispatcherUnhandledException += (_, ex) =>
        {
            AppLog.Error($"unhandled: {ex.Exception.GetType().Name}: {ex.Exception.Message}");
            ex.Handled = true;
        };
        _host = new AppHost(demo);
        _host.Panel.StaysOpen = e.Args.Contains("--stay");
        if (demo && Enum.TryParse<Core.Storage.ThemeSetting>(e.Args.FirstOrDefault(a => a.StartsWith("--theme="))?[8..], true, out var theme))
            _host.Settings.Update(s => s with { Theme = theme });
        var screen = e.Args.FirstOrDefault(a => a.StartsWith("--screen="))?[9..];
        if (e.Args.FirstOrDefault(a => a.StartsWith("--tab="))?[6..] == "all") _host.Panel.ShowTab(Core.Storage.DefaultTab.AllUsage);
        if (Enum.TryParse<UI.Screen>(screen, true, out var s)) _host.Panel.ShowScreen(s);
        else if (demo || e.Args.Contains("--show")) _host.Panel.ShowScreen(UI.Screen.Dashboard);
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _host?.Dispose();
        _single?.Dispose();
        base.OnExit(e);
    }
}
