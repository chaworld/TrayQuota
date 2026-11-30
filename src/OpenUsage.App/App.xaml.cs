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
        var demo = e.Args.Contains("--demo");
        _single = new Mutex(true, demo ? @"Local\OpenUsage.Windows.Demo" : @"Local\OpenUsage.Windows", out var first);
        if (!first)
        {
            MessageBox.Show("OpenUsage is already running. Click its icon in the notification area.", "OpenUsage");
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
