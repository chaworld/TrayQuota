using System.Runtime;
using System.Runtime.InteropServices;
using System.Windows.Threading;

namespace TrayQuota.App.Platform;

/// Keeps a tray app small while nobody is looking at it: once the panel has been hidden for a moment,
/// compact the managed heap and hand the process's pages back to Windows. Pages come back as soft
/// faults (from the standby list) the next time the panel opens, which costs well under a frame.
public sealed class MemoryTrim
{
    private readonly DispatcherTimer _timer;
    private readonly Func<bool> _idle;
    private DateTime _lastTrim = DateTime.MinValue;

    /// idle: true while trimming is safe (the panel is hidden).
    public MemoryTrim(Dispatcher ui, Func<bool> idle)
    {
        _idle = idle;
        _timer = new DispatcherTimer(DispatcherPriority.ApplicationIdle, ui) { Interval = TimeSpan.FromSeconds(2) };
        _timer.Tick += (_, _) => { _timer.Stop(); if (_idle()) Trim(); };
    }

    /// Trim soon (after the panel hides, after startup).
    public void Soon() { _timer.Stop(); _timer.Start(); }

    /// Trim again after background work touched memory, at most once a minute.
    public void AfterWork()
    {
        if (DateTime.UtcNow - _lastTrim > TimeSpan.FromMinutes(1)) Soon();
    }

    private void Trim()
    {
        _lastTrim = DateTime.UtcNow;
        GCSettings.LargeObjectHeapCompactionMode = GCLargeObjectHeapCompactionMode.CompactOnce;
        GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, blocking: true, compacting: true);
        GC.WaitForPendingFinalizers();
        SetProcessWorkingSetSize(GetCurrentProcess(), -1, -1);
    }

    [DllImport("kernel32.dll")] private static extern IntPtr GetCurrentProcess();
    [DllImport("kernel32.dll")] private static extern bool SetProcessWorkingSetSize(IntPtr process, nint min, nint max);
}
