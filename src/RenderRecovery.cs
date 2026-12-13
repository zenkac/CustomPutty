using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;

namespace EquipLink;

/// <summary>
/// Keeps the WPF parts of EquipLink drawable when Windows moves the session between a
/// remote desktop connection and the local console. Hardware (Direct3D) rendering loses
/// its device in that switch and WPF can leave every window black while the embedded
/// PuTTY windows, which draw themselves, still show. Software rendering has no device to
/// lose; after a session or display change every window is also rebuilt and repainted
/// and the embedded terminals are fitted to their panes again.
/// </summary>
internal static class RenderRecovery
{
    private static Application? app;
    private static bool pending;

    /// <summary>Number of repaint passes so far (tests read it).</summary>
    public static int Recoveries { get; private set; }
    public static string LastReason { get; private set; } = "";

    /// <summary>Call before the first window is created.</summary>
    public static void Install(Application application)
    {
        RenderOptions.ProcessRenderMode = RenderMode.SoftwareOnly;
        if (app != null) return;
        app = application;
        SystemEvents.SessionSwitch += OnSessionSwitch;
        SystemEvents.DisplaySettingsChanged += OnDisplayChanged;
        application.Exit += (_, _) => { SystemEvents.SessionSwitch -= OnSessionSwitch; SystemEvents.DisplaySettingsChanged -= OnDisplayChanged; };
    }

    private static void OnSessionSwitch(object? sender, SessionSwitchEventArgs e)
    {
        if (e.Reason is SessionSwitchReason.ConsoleConnect or SessionSwitchReason.RemoteConnect or SessionSwitchReason.SessionUnlock or SessionSwitchReason.SessionLogon)
            Schedule("session " + e.Reason);
    }

    private static void OnDisplayChanged(object? sender, EventArgs e) => Schedule("display change");

    /// <summary>
    /// Repaints now and twice more shortly after, because the desktop may still be switching
    /// when the event arrives. The next time a window is activated it is repainted once more.
    /// </summary>
    public static void Schedule(string reason)
    {
        var dispatcher = app?.Dispatcher;
        if (dispatcher == null || dispatcher.HasShutdownStarted) return;
        Log(reason);
        dispatcher.BeginInvoke(DispatcherPriority.Background, () =>
        {
            pending = true;
            Repaint(reason);
            foreach (int delay in new[] { 800, 2500 })
            {
                var timer = new DispatcherTimer(DispatcherPriority.Background, dispatcher) { Interval = TimeSpan.FromMilliseconds(delay) };
                timer.Tick += (_, _) => { timer.Stop(); Repaint(reason); };
                timer.Start();
            }
        });
    }

    /// <summary>Called when a window is activated: finishes a recovery the user is returning to.</summary>
    public static void OnActivated()
    {
        if (!pending) return;
        pending = false;
        Repaint("activated after a session change");
    }

    public static void Repaint(string reason)
    {
        if (app == null) return;
        foreach (Window window in app.Windows) Repaint(window);
        Recoveries++; LastReason = reason;
    }

    private static void Repaint(Window window)
    {
        try
        {
            if (PresentationSource.FromVisual(window) is HwndSource source && !source.IsDisposed)
            {
                // Changing the mode makes WPF build a fresh render target for the window.
                if (source.CompositionTarget is { } target) { target.RenderMode = RenderMode.Default; target.RenderMode = RenderMode.SoftwareOnly; }
                RedrawWindow(source.Handle, IntPtr.Zero, IntPtr.Zero, RdwInvalidate | RdwErase | RdwFrame | RdwAllChildren | RdwUpdateNow);
            }
            window.InvalidateVisual();
            window.UpdateLayout();
            if (window is MainWindow main) main.RefreshTerminalViewports();
        }
        catch (Exception error) when (error is InvalidOperationException or ExternalException) { Log("repaint failed: " + error.Message); }
    }

    private static void Log(string text)
    {
        if (App.IsTesting) return;
        try
        {
            string path = Path.Combine(AppPaths.Root, "display-events.log");
            if (File.Exists(path) && new FileInfo(path).Length > 256 * 1024) File.Delete(path);
            File.AppendAllText(path, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {text} (render tier {RenderCapability.Tier >> 16}, software)" + Environment.NewLine);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    private const uint RdwInvalidate = 0x0001, RdwErase = 0x0004, RdwAllChildren = 0x0080, RdwUpdateNow = 0x0100, RdwFrame = 0x0400;
    [DllImport("user32.dll")] private static extern bool RedrawWindow(IntPtr window, IntPtr update, IntPtr region, uint flags);
}
