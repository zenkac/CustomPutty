using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;

namespace EquipLink;

/// <summary>
/// Keeps the window usable when Windows moves the session between a remote desktop
/// connection and the local console.
///
/// WPF draws every window of a process on one render thread. When a single draw call
/// fails in a way WPF does not expect (for example "access denied" while the desktop is
/// being switched) that thread stops for good: UCEERR_RENDERTHREADFAILURE, 0x88980406.
/// From then on every window and dialog of the process stays black or blank, and
/// repainting cannot help. Three layers deal with that:
///   1. Nothing is drawn during a switch. The windows are hidden natively from the
///      disconnect until the new desktop has settled, which stops WPF's draw calls.
///   2. The render thread is checked after a switch, when the window is activated, when
///      it closes and every few seconds. If it has stopped, the workspace moves to a new
///      process that takes over the open PuTTY windows (see WorkspaceHandover.cs).
///   3. While it is stopped, confirmations use native message boxes (see Dialogs).
/// </summary>
internal static class RenderRecovery
{
    private const int RenderThreadFailure = unchecked((int)0x88980406);
    /// <summary>Quiet time after the last session or display event before drawing resumes.</summary>
    private static readonly TimeSpan SettleTime = TimeSpan.FromMilliseconds(1200);
    /// <summary>Once a screen is connected, the windows never stay hidden longer than this, whatever Windows reports.</summary>
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(20);

    private static Application? app;
    private static readonly List<IntPtr> hidden = [];
    private static DispatcherTimer? poll;
    private static DispatcherTimer? heartbeat;
    private static IntPtr foreground;
    private static DateTime lastChange;
    private static DateTime? connectedSince;
    private static HwndSource? probe;
    private static bool recovering;
    private static bool probing;

    /// <summary>The render thread has stopped; nothing WPF draws will appear in this process again.</summary>
    public static bool Dead { get; private set; }
    /// <summary>The windows are hidden because the session is being switched.</summary>
    public static bool Paused { get; private set; }
    /// <summary>Completed waits for a switch to settle (tests read it).</summary>
    public static int Settled { get; private set; }
    /// <summary>Starts the recovery; tests replace it.</summary>
    internal static Action? RecoverForTest { get; set; }

    /// <summary>Call before the first window is created.</summary>
    public static void Install(Application application)
    {
        // No graphics device to lose; the draw calls that remain are the ones layer 1 stops.
        RenderOptions.ProcessRenderMode = RenderMode.SoftwareOnly;
        if (app != null) return;
        app = application;
        SystemEvents.SessionSwitch += OnSessionSwitch;
        SystemEvents.DisplaySettingsChanged += OnDisplayChanged;
        application.Exit += (_, _) => Uninstall();
        if (App.IsTesting) return;
        heartbeat = new DispatcherTimer(DispatcherPriority.Background, application.Dispatcher) { Interval = TimeSpan.FromSeconds(5) };
        heartbeat.Tick += (_, _) =>
        {
            // Normally a session event pauses first; this covers one that never arrived.
            if (!Paused && !Dead && !SessionState().Connected) Changed("no screen connected", true);
            else Check();
        };
        heartbeat.Start();
    }

    public static void Uninstall()
    {
        SystemEvents.SessionSwitch -= OnSessionSwitch;
        SystemEvents.DisplaySettingsChanged -= OnDisplayChanged;
        poll?.Stop();
        heartbeat?.Stop();
    }

    private static void OnSessionSwitch(object? sender, SessionSwitchEventArgs e)
    {
        if (e.Reason is SessionSwitchReason.SessionLock or SessionSwitchReason.SessionLogoff) return;
        // A connect pauses too: the disconnect before it may have been missed, and the display is changing now.
        Post("session " + e.Reason, e.Reason is SessionSwitchReason.RemoteDisconnect or SessionSwitchReason.ConsoleDisconnect
            or SessionSwitchReason.RemoteConnect or SessionSwitchReason.ConsoleConnect);
    }

    private static void OnDisplayChanged(object? sender, EventArgs e) => Post("display change", false);

    private static void Post(string reason, bool pause)
    {
        var dispatcher = app?.Dispatcher;
        if (dispatcher == null || dispatcher.HasShutdownStarted) return;
        // Ahead of any queued drawing.
        dispatcher.BeginInvoke(DispatcherPriority.Send, () => Changed(reason, pause));
    }

    /// <summary>A session or display change: optionally stop drawing, then wait for it to settle.</summary>
    internal static void Changed(string reason, bool pause)
    {
        Log(reason);
        lastChange = DateTime.UtcNow;
        if (pause) { connectedSince = null; Pause(); }
        Watch();
    }

    /// <summary>
    /// Hides every visible window natively. WPF then disables its render target and waits for
    /// the render thread to acknowledge it, so no draw call is made until they are shown again.
    /// Window.Hide is not used: it would end modal dialogs and change the visual tree.
    /// </summary>
    private static void Pause()
    {
        if (Dead) return;
        if (!Paused) foreground = GetForegroundWindow();
        Paused = true;
        foreach (var source in PresentationSource.CurrentSources.OfType<HwndSource>().ToArray())
        {
            if (source.IsDisposed || source == probe || source.Handle == IntPtr.Zero || !IsWindowVisible(source.Handle)) continue;
            if (!hidden.Contains(source.Handle)) hidden.Add(source.Handle);
            Native.ShowWindow(source.Handle, 0); // SW_HIDE
        }
    }

    private static void Resume()
    {
        Paused = false;
        foreach (var window in hidden) if (Native.IsWindow(window)) Native.ShowWindow(window, 8); // SW_SHOWNA
        // Hiding the active window made Windows activate another one.
        if (hidden.Contains(foreground)) Native.SetForegroundWindow(foreground);
        hidden.Clear();
    }

    private static void Watch()
    {
        if (app == null) return;
        if (poll == null)
        {
            poll = new DispatcherTimer(DispatcherPriority.Normal, app.Dispatcher) { Interval = TimeSpan.FromMilliseconds(250) };
            poll.Tick += (_, _) => Poll();
        }
        poll.Start();
    }

    /// <summary>Polls instead of waiting for one more event, so a missed event can never leave the windows hidden.</summary>
    private static void Poll()
    {
        var now = DateTime.UtcNow;
        var (connected, locked) = SessionState();
        if (Paused) Pause(); // Also hides windows that opened in the meantime.
        if (!connected) { connectedSince = null; return; }
        connectedSince ??= now;
        if ((locked || now - lastChange < SettleTime) && now - connectedSince < Patience) return;
        // The user is answering a native question; do not replace the workspace underneath it.
        if (Dead && Dialogs.NativeOpen) return;
        poll!.Stop();
        connectedSince = null;
        Settle();
    }

    private static void Settle()
    {
        bool wasPaused = Paused;
        if (wasPaused) Resume();
        if (Check())
        {
            // A failed present that WPF does survive leaves the old picture; ask for a new one.
            foreach (Window window in app!.Windows)
            {
                if (PresentationSource.FromVisual(window) is HwndSource { IsDisposed: false } source) InvalidateRect(source.Handle, IntPtr.Zero, true);
                if (window is MainWindow main) main.RefreshTerminalViewports();
            }
            // The failure happens on another thread, so look again once the new frames are out.
            foreach (int delay in new[] { 700, 3000 }) After(delay, () => Check());
            Log(wasPaused ? "drawing resumed" : "display settled");
        }
        Settled++;
        if (Dead) Recover();
    }

    private static void After(int milliseconds, Action action)
    {
        var timer = new DispatcherTimer(DispatcherPriority.Normal, app!.Dispatcher) { Interval = TimeSpan.FromMilliseconds(milliseconds) };
        timer.Tick += (_, _) => { timer.Stop(); action(); };
        timer.Start();
    }

    /// <summary>
    /// True while the render thread works. It can stop without any exception, so this asks: a
    /// one pixel window that is never shown has its render target switched off, and WPF waits
    /// for the render thread to confirm that. Takes well under a millisecond.
    /// </summary>
    public static bool Check()
    {
        if (Dead) return false;
        if (Paused || app == null || !app.Dispatcher.CheckAccess() || app.Dispatcher.HasShutdownStarted) return true;
        probing = true;
        try
        {
            if (probe == null || probe.IsDisposed)
                probe = new HwndSource(new HwndSourceParameters("RenderCheck") { Width = 1, Height = 1, WindowStyle = unchecked((int)0x80000000), ExtendedWindowStyle = 0x08000080 });
            else SendMessage(probe.Handle, WmShowWindow, new IntPtr(1), IntPtr.Zero);
            // Ends switched off, so the probe itself never draws.
            SendMessage(probe.Handle, WmShowWindow, IntPtr.Zero, IntPtr.Zero);
        }
        catch (Exception error) when (IsRenderFailure(error) || FromDrawing(error)) { Failed(error); }
        finally { probing = false; }
        return !Dead; // A failure normally arrives through DispatcherUnhandledException, which calls Handle.
    }

    /// <summary>For the unhandled exception handler: true when the render thread caused it and recovery has taken over.</summary>
    public static bool Handle(Exception error)
    {
        if (IsRenderFailure(error)) { Failed(error); return true; }
        if (!FromDrawing(error)) return false;
        // The compiler may have left the telling frame out of the trace. Nothing but a stopped
        // render thread makes the check itself fail; anywhere else, let the check decide.
        if (probing) Failed(error); else Check();
        return Dead;
    }

    private static void Failed(Exception error)
    {
        if (Dead) return;
        Dead = true;
        Log("render thread stopped: 0x" + error.HResult.ToString("X8"));
        Resume();
        lastChange = DateTime.UtcNow;
        Watch();
    }

    /// <summary>
    /// The render thread reports its end from the next call that waits for it, with the original
    /// code, as OutOfMemoryException when it ran out of GDI or memory, or as InvalidOperationException.
    /// </summary>
    internal static bool IsRenderFailure(Exception? error)
    {
        for (; error != null; error = error.InnerException)
        {
            if (error.HResult == RenderThreadFailure) return true;
            if (error is OutOfMemoryException or InvalidOperationException or ExternalException
                && error.StackTrace is string trace && (trace.Contains("DUCE.Channel.SyncFlush") || trace.Contains("NotifyPartitionIsZombie"))) return true;
        }
        return false;
    }

    /// <summary>Thrown by the part of WPF that talks to the render thread itself, not by something it called.</summary>
    private static bool FromDrawing(Exception error)
    {
        if (error is not (OutOfMemoryException or InvalidOperationException or ExternalException)) return false;
        string top = (error.StackTrace ?? "").Split('\n')[0];
        return top.Contains("System.Windows.Interop.HwndTarget.") || top.Contains("System.Windows.Media.MediaContext.") || top.Contains("System.Windows.Media.Composition.");
    }

    private static void Recover()
    {
        if (recovering) return;
        recovering = true;
        if (RecoverForTest != null) { RecoverForTest(); return; }
        if (App.IsTesting) return;
        if (app!.MainWindow is MainWindow main) { main.RecoverFromRenderFailure(); return; }
        Dialogs.Native("화면을 그리는 기능이 멈췄습니다. 프로그램을 닫습니다. 다시 실행해 주세요.", MessageBoxButton.OK, MessageBoxImage.Warning);
        Environment.Exit(1);
    }

    /// <summary>The user chose to keep the stopped window for now; the next session or display change offers recovery again.</summary>
    internal static void Postponed() => recovering = false;

    /// <summary>Tests that keep the process after closing a window leave this off.</summary>
    internal static bool ExitInTests { get; set; }

    /// <summary>Closing windows can throw inside WPF once rendering has stopped; make sure the process still ends.</summary>
    internal static void ExitSoon()
    {
        if (App.IsTesting && !ExitInTests) return;
        foreach (var source in PresentationSource.CurrentSources.OfType<HwndSource>().ToArray()) if (!source.IsDisposed) Native.ShowWindow(source.Handle, 0);
        void Later(int milliseconds, Action action) => new Thread(() => { Thread.Sleep(milliseconds); action(); }) { IsBackground = true }.Start();
        Later(1500, () => Environment.Exit(0));
        Later(4000, () => System.Diagnostics.Process.GetCurrentProcess().Kill());
    }

    /// <summary>Whether the session has a screen attached, and whether it is locked. Unknown counts as usable.</summary>
    internal static (bool Connected, bool Locked) SessionState()
    {
        const int sessionInfoEx = 25;
        if (!WTSQuerySessionInformationW(IntPtr.Zero, -1, sessionInfoEx, out var buffer, out int size) || buffer == IntPtr.Zero) return (true, false);
        try
        {
            // WTSINFOEXW: Level, padding, SessionId, SessionState (4 = disconnected), SessionFlags (0 = locked, 1 = unlocked).
            // Only a definite "disconnected" counts: windows must never stay hidden while someone is looking.
            if (size < 20 || Marshal.ReadInt32(buffer, 0) != 1) return (true, false);
            return (Marshal.ReadInt32(buffer, 12) != 4, Marshal.ReadInt32(buffer, 16) == 0);
        }
        finally { WTSFreeMemory(buffer); }
    }

    internal static void Log(string text)
    {
        if (App.IsTesting) return;
        try
        {
            string path = Path.Combine(AppPaths.Root, "display-events.log");
            if (File.Exists(path) && new FileInfo(path).Length > 256 * 1024) File.Delete(path);
            File.AppendAllText(path, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} [{Environment.ProcessId}] {text}" + Environment.NewLine);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    private const int WmShowWindow = 0x0018;
    [DllImport("user32.dll")] private static extern bool InvalidateRect(IntPtr window, IntPtr area, bool erase);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr window);
    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll", EntryPoint = "SendMessageW")] private static extern IntPtr SendMessage(IntPtr window, int message, IntPtr wParam, IntPtr lParam);
    [DllImport("wtsapi32.dll")] private static extern bool WTSQuerySessionInformationW(IntPtr server, int session, int infoClass, out IntPtr buffer, out int bytes);
    [DllImport("wtsapi32.dll")] private static extern void WTSFreeMemory(IntPtr buffer);
}
