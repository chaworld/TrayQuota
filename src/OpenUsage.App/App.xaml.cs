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
        if (demo || e.Args.Contains("--show")) _host.Panel.ShowScreen(UI.Screen.Dashboard);
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _host?.Dispose();
        _single?.Dispose();
        base.OnExit(e);
    }
}
