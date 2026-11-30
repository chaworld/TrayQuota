using System.Runtime.CompilerServices;
using OpenUsage.Core.Net;

namespace OpenUsage.Core.Tests;

/// Tests never open a real browser. Without this, a test class that restores the launcher it captured
/// could hand the real one back while a login test in another class is running in parallel, and that
/// test would open cursor.com or devin.ai sign-in pages in the user's browser.
internal static class NoBrowser
{
    [ModuleInitializer]
    internal static void Install() => BrowserLauncher.Open = _ => { };
}

public class NoBrowserTests
{
    [Fact]
    public void TheRealLauncherIsNeverInstalled() =>
        Assert.NotEqual(typeof(BrowserLauncher).Assembly, BrowserLauncher.Open.Method.Module.Assembly);
}
