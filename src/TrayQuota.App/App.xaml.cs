using System.Windows;
using TrayQuota.Core;

namespace TrayQuota.App;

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
        _single = new Mutex(true, demo ? @"Local\TrayQuota.Windows.Demo" : @"Local\TrayQuota.Windows", out var first);
        if (!first)
        {
            MessageBox.Show("TrayQuota 已在執行中,請點選通知區域裡的圖示。", "TrayQuota");
            Shutdown();
            return;
        }
        // The build before the rename shares the data folder; two copies would overwrite each other's files.
        if (!demo && Mutex.TryOpenExisting(@"Local\OpenUsage.Windows", out var legacy))
        {
            legacy.Dispose();
            MessageBox.Show("舊版(OpenUsage for Windows)仍在執行。請先從通知區域結束它,再開啟 TrayQuota。", "TrayQuota");
            Shutdown();
            return;
        }
        if (!demo) Platform.Autostart.MigrateLegacy();
        DispatcherUnhandledException += (_, ex) =>
        {
            // Type and the throwing method only: a message may quote a request or a response.
            var where = ex.Exception.TargetSite is { } m ? $" in {m.DeclaringType?.Name}.{m.Name}" : "";
            AppLog.Error($"unhandled: {ex.Exception.GetType().Name}{where}");
            // A UI handler's failure is survivable; running out of memory or a corrupted process is not.
            ex.Handled = ex.Exception is not (OutOfMemoryException or InsufficientExecutionStackException or AccessViolationException);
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
