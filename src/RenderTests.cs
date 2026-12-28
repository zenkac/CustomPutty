using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;

namespace EquipLink;

/// <summary>
/// Checks what happens around a remote desktop switch and after WPF's render thread has stopped.
/// The render thread is really stopped here, by running this test process out of GDI handles.
/// Terminals connect to loopback listeners only; no equipment is contacted.
/// </summary>
public static class RenderTests
{
    private const string FinishFile = "finish", ResumeReport = "render-resume-report.txt";

    public static async Task RunAsync()
    {
        if (!App.IsTesting) throw new InvalidOperationException("Render tests run only in an explicit test run.");
        var report = new StringBuilder();
        void Check(string label, bool ok) { report.AppendLine((ok ? "PASS: " : "FAIL: ") + label); if (!ok) throw new InvalidOperationException("FAIL: " + label); }
        await using var telnet = new Loopback();
        var terminals = new List<int>(); Process? child = null; Window? main = null;
        try
        {
            Check("The render thread's error code is recognised", RenderRecovery.IsRenderFailure(new COMException("x", unchecked((int)0x88980406))) && RenderRecovery.IsRenderFailure(new InvalidOperationException("x", new COMException("y", unchecked((int)0x88980406)))));
            Check("Other errors are not taken for a stopped render thread", !RenderRecovery.IsRenderFailure(new COMException("x", unchecked((int)0x80004005))) && !RenderRecovery.IsRenderFailure(new OutOfMemoryException()) && !RenderRecovery.IsRenderFailure(new InvalidOperationException("x")) && !RenderRecovery.IsRenderFailure(null));
            Check("The session reports a connected screen", RenderRecovery.SessionState().Connected);

            // A new process that cannot start must not cost any terminal.
            var data = new AppStore { Settings = new() { AutoStartX = false } };
            var first = Offscreen(new MainWindow(data)); main = first; first.Show();
            var lonely = await telnet.OpenAsync(first, "SEPARATE"); terminals.Add(lonely.Id);
            var lonelyWindow = lonely.Pane.Host.TerminalHandle;
            bool moved = await first.HandOverAsync(_ => Process.Start(new ProcessStartInfo("cmd.exe", "/c exit 3") { CreateNoWindow = true, UseShellExecute = false }), exit: false);
            Check("A replacement that fails to start is reported", !moved);
            Check("Its terminal then keeps running in a window of its own", Running(lonely.Id) && Native.GetParent(lonelyWindow) == IntPtr.Zero && IsWindowVisible(lonelyWindow) && (Native.GetWindowLongPtr(lonelyWindow, -16).ToInt64() & 0x40000000L) == 0);
            Check("A failed handover leaves no file behind", Directory.GetFiles(AppPaths.Root, "handover-*").Length == 0);
            End(lonely.Id); first.Close();

            // Remote desktop switch: nothing is drawn from the disconnect until the new screen has settled.
            var window = Offscreen(new MainWindow(data)); main = window; window.Show();
            var sessions = new List<Terminal>();
            for (int i = 1; i <= 3; i++) { var next = await telnet.OpenAsync(window, "KEEP " + i, log: i == 1); sessions.Add(next); terminals.Add(next.Id); }
            window.SetLayoutForTest("columns"); await Settle(window);
            var handles = sessions.Select(s => s.Pane.Host.TerminalHandle).ToArray();
            var handle = new WindowInteropHelper(window).Handle;
            var dialog = new FormDialog(window, "SWITCH TEST", 400) { ShowActivated = false, WindowStartupLocation = WindowStartupLocation.Manual, Left = -30000, Top = -30000 };
            dialog.Show(); await Settle(window); var dialogHandle = new WindowInteropHelper(dialog).Handle;
            Check("The window is drawn before the switch", RenderRecovery.Check() && Drawn(handle));
            int settled = RenderRecovery.Settled;
            RenderRecovery.Changed("session RemoteDisconnect (test)", true);
            Check("A disconnect hides every window natively", RenderRecovery.Paused && !IsWindowVisible(handle) && !IsWindowVisible(dialogHandle));
            Check("WPF still regards them as open, so dialogs do not end", window.IsVisible && dialog.IsVisible);
            await Task.Delay(600);
            Check("They stay hidden until the display has been quiet", RenderRecovery.Paused && !IsWindowVisible(handle));
            RenderRecovery.Changed("session ConsoleConnect (test)", true);
            await Until(() => RenderRecovery.Settled > settled, 30);
            await Settle(window);
            Check("They return by themselves on the connected screen", !RenderRecovery.Paused && IsWindowVisible(handle) && IsWindowVisible(dialogHandle) && RenderRecovery.Check() && Drawn(handle));
            Check("The switch keeps every terminal", sessions.Select(s => s.Pane.Host.TerminalHandle).SequenceEqual(handles) && sessions.All(s => s.Pane.Host.Embedded));
            settled = RenderRecovery.Settled; RenderRecovery.Changed("display change (test)", false);
            Check("A display change alone does not hide anything", !RenderRecovery.Paused && IsWindowVisible(handle));
            await Until(() => RenderRecovery.Settled > settled, 30);
            dialog.Close();

            // The render thread stops for real.
            bool recovery = false; RenderRecovery.RecoverForTest = () => recovery = true;
            await StopRenderThreadAsync(window);
            Check("A stopped render thread is detected", RenderRecovery.Dead && !RenderRecovery.Check());
            window.Width += 20; window.Height += 20; await Task.Delay(200);
            string errors = Path.Combine(AppPaths.Root, "errors.log");
            Check("Its many follow-up errors are recorded once", File.Exists(errors) && File.ReadLines(errors).Count(line => line.StartsWith("20", StringComparison.Ordinal)) == 1);
            await Until(() => recovery, 30);
            Check("Recovery starts by itself", recovery);
            var asked = new List<string>(); Dialogs.NativeForTest = (message, _) => { asked.Add(message); return MessageBoxResult.Yes; };
            Check("Confirmations switch to native message boxes", Dialogs.Confirm(window, "TEST", "native question", "OK", true) && asked.SequenceEqual(["native question"]));
            Dialogs.Notice(window, "TEST", "native notice"); Check("So do notices", asked.Last() == "native notice"); asked.Clear();

            // A real second process takes the terminals over.
            string logFile = sessions[0].Pane.Host.LogFile!, state = "";
            window.ToggleSidebarForTest();
            moved = await window.HandOverAsync(file => { state = File.ReadAllText(file); child = Start("--render-resume", file); return Process.GetProcessById(child.Id); }, exit: false);
            string resumeReport = Path.Combine(AppPaths.Root, ResumeReport);
            Check("The new process confirms that it has the terminals", moved);
            Check("The handover file holds no password field and is gone", state.Length > 0 && !state.Contains("EncryptedPassword") && Directory.GetFiles(AppPaths.Root, "handover-*").Length == 0);
            Check("The old window no longer owns a terminal", sessions.All(s => !s.Pane.Host.HasProcess && s.Pane.Host.TerminalHandle == IntPtr.Zero));
            for (int i = 0; i < sessions.Count; i++) await sessions[i].ExpectAsync("FROM_NEW_PROCESS_" + i);
            Check("Every connection continues: input typed in the new process arrives", sessions.All(s => s.Connected && Running(s.Id)));
            await sessions[0].SendAsync("AFTER_HANDOVER\r\n");
            await Until(() => ReadShared(logFile).Contains("AFTER_HANDOVER"), 5);
            Check("The output log of a handed over terminal continues", ReadShared(logFile).Contains("AFTER_HANDOVER"));
            File.WriteAllText(Path.Combine(AppPaths.Root, FinishFile), "");
            await child!.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(40));
            report.Append(File.Exists(resumeReport) ? File.ReadAllText(resumeReport) : "");
            Check("The new process passes its own checks", child.ExitCode == 0);
            Check("Closing the new window ends its terminals", sessions.All(s => !Running(s.Id)));

            // The case from the bug report: closing the window must work without WPF.
            string closeRoot = Path.Combine(AppPaths.Root, "close");
            using var closing = Start("--render-close", null, closeRoot);
            await closing.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(60));
            string closeReport = Path.Combine(closeRoot, "render-close-report.txt");
            report.Append(File.Exists(closeReport) ? File.ReadAllText(closeReport) : "");
            Check("A window that cannot draw closes, and its process ends", closing.ExitCode == 0 && File.Exists(closeReport) && !File.ReadAllText(closeReport).Contains("FAIL"));
            int closedTerminal = int.Parse(File.ReadAllText(Path.Combine(closeRoot, "terminal.txt")));
            Check("Its terminal ends with it", !Running(closedTerminal));
            report.AppendLine(); report.AppendLine("Not covered here: a real switch between Remote Desktop and the local console needs a second computer.");
            File.WriteAllText(Path.Combine(AppPaths.Root, "render-test-report.txt"), report.ToString());
        }
        catch (Exception error) { File.WriteAllText(Path.Combine(AppPaths.Root, "render-test-report.txt"), report + "\nFAIL: " + error); throw; }
        finally
        {
            Dialogs.NativeForTest = null; RenderRecovery.RecoverForTest = null;
            try { if (child is { HasExited: false }) child.Kill(); } catch (InvalidOperationException) { }
            foreach (int id in terminals) End(id);
            main?.Close();
        }
    }

    /// <summary>The replacement process of RunAsync.</summary>
    public static async Task ResumeAsync(string file)
    {
        var report = new StringBuilder(); bool failed = false;
        void Check(string label, bool ok) { report.AppendLine((ok ? "PASS: " : "FAIL: ") + "[new process] " + label); failed |= !ok; }
        try
        {
            string outside = Path.Combine(Path.GetTempPath(), "handover-outside.json");
            Check("Only handover files from the data folder are accepted", WorkspaceHandover.Take(outside) == null && WorkspaceHandover.Take(Path.Combine(AppPaths.Root, "settings.json")) == null);
            var state = WorkspaceHandover.Take(file) ?? throw new InvalidOperationException("No handover state.");
            var placed = new MainWindow(new AppStore()); placed.PrepareResume(new WorkspaceHandover { Bounds = [60, 70, 1160, 830] });
            var placedHandle = new WindowInteropHelper(placed).EnsureHandle(); Native.GetWindowRect(placedHandle, out var area);
            Check("The window opens where the old one was", !IsWindowVisible(placedHandle) && area.Right - area.Left == 1100 && area.Bottom - area.Top == 760);
            placed.Close();

            Check("The old window's size was recorded", state.Bounds.Length == 4 && state.Bounds[2] - state.Bounds[0] > 800);
            state.Bounds = []; // Windows would move an offscreen test window onto the screen.
            var expected = state.Sessions.ToArray();
            var window = Offscreen(new MainWindow(new AppStore { Settings = new() { AutoStartX = false } })); window.PrepareResume(state); window.Show();
            int kept = await window.ResumeAsync(state); await Settle(window);
            Check("Every terminal was taken over", kept == 3);
            Check("The split view and its order are restored", window.VisiblePanesForTest.Count == 2 && window.VisiblePanesForTest.Select(p => p.Equipment.Name).SequenceEqual(state.Slots.Select(i => expected[i].Equipment.Name)) && window.ActiveForTest?.Equipment.Name == expected[state.Active].Equipment.Name);
            Check("The sidebar stays as it was", window.SidebarWidthForTest == 0);
            Check("The PuTTY windows are embedded in the new window", window.VisiblePanesForTest.All(p => p.Host.Embedded && expected.Any(s => s.ProcessId == p.Host.ProcessId && s.Window == p.Host.TerminalHandle.ToInt64()) && IsWindowVisible(p.Host.TerminalHandle) && Inside(new WindowInteropHelper(window).Handle, p.Host.TerminalHandle)));
            Check("They fill their panes", window.VisiblePanesForTest.All(p => p.Host.ClientSizePixels is { Width: > 200, Height: > 200 }));
            Check("The new window is drawn", RenderRecovery.Check() && Drawn(new WindowInteropHelper(window).Handle));
            for (int i = 0; i < expected.Length; i++)
            {
                var pane = window.PaneForTest(i); window.ShowSessionForTest(pane); await Settle(window);
                pane.Host.Send("echo FROM_NEW_PROCESS_" + i, true);
            }
            await Until(() => File.Exists(Path.Combine(AppPaths.Root, FinishFile)), 30);
            for (int i = expected.Length - 1; i >= 0; i--) window.CloseForTest(window.PaneForTest(i));
            Check("Its terminals close like any other", expected.All(s => !Running(s.ProcessId)));
            window.Close();
        }
        catch (Exception error) { report.AppendLine("FAIL: [new process] " + error); failed = true; }
        File.WriteAllText(Path.Combine(AppPaths.Root, ResumeReport), report.ToString());
        if (failed) Environment.Exit(1);
    }

    /// <summary>Closes a window whose render thread has stopped. This process only ends if the app ends it.</summary>
    public static async Task CloseAsync()
    {
        var report = new StringBuilder(); string path = Path.Combine(AppPaths.Root, "render-close-report.txt");
        void Check(string label, bool ok) { report.AppendLine((ok ? "PASS: " : "FAIL: ") + "[closing] " + label); File.WriteAllText(path, report.ToString()); }
        var telnet = new Loopback();
        var window = Offscreen(new MainWindow(new AppStore { Settings = new() { AutoStartX = false } })); window.Show();
        var terminal = await telnet.OpenAsync(window, "CLOSE"); File.WriteAllText(Path.Combine(AppPaths.Root, "terminal.txt"), terminal.Id.ToString());
        await StopRenderThreadAsync(window);
        Check("The render thread has stopped", RenderRecovery.Dead);
        var answers = new Queue<MessageBoxResult>([MessageBoxResult.No, MessageBoxResult.Yes]); int asked = 0;
        Dialogs.NativeForTest = (_, _) => { asked++; return answers.Dequeue(); };
        window.Close(); await Task.Delay(200);
        Check("Answering No in the native question keeps the terminal", asked == 1 && Running(terminal.Id));
        RenderRecovery.ExitInTests = true;
        window.Close();
        Check("Answering Yes closes", asked == 2);
    }

    private static Process Start(string mode, string? file, string? root = null)
    {
        var info = new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = false };
        info.ArgumentList.Add(mode); info.ArgumentList.Add(root ?? AppPaths.Root); if (file != null) info.ArgumentList.Add(file);
        return Process.Start(info)!;
    }
    private static MainWindow Offscreen(MainWindow window)
    {
        window.Width = 1200; window.Height = 800; window.Left = -30000; window.Top = -30000;
        window.ShowInTaskbar = false; window.ShowActivated = false; window.WindowStartupLocation = WindowStartupLocation.Manual; return window;
    }
    private static async Task Settle(MainWindow window)
    {
        await window.Dispatcher.InvokeAsync(window.UpdateLayout, DispatcherPriority.ApplicationIdle); window.RefreshTerminalViewports(); await Task.Delay(250);
    }
    private static async Task Until(Func<bool> done, int seconds)
    {
        var deadline = DateTime.UtcNow.AddSeconds(seconds); while (!done() && DateTime.UtcNow < deadline) await Task.Delay(50);
    }
    /// <summary>Drawing without GDI handles fails inside WPF exactly where a failed draw call does. The handles are freed again.</summary>
    private static async Task StopRenderThreadAsync(Window window)
    {
        for (int round = 0; round < 5 && !RenderRecovery.Dead; round++)
        {
            var objects = new List<IntPtr>(12000);
            try
            {
                while (objects.Count < 20000 && CreateBitmap(1, 1, 1, 1, IntPtr.Zero) is var bitmap && bitmap != IntPtr.Zero) objects.Add(bitmap);
                window.Width += 60; window.InvalidateVisual(); await Task.Delay(400);
            }
            finally { foreach (var item in objects) Native.DeleteObject(item); }
            await Task.Delay(100); RenderRecovery.Check();
        }
    }
    private static bool Running(int id) { try { using var process = Process.GetProcessById(id); return !process.HasExited; } catch (Exception error) when (error is ArgumentException or InvalidOperationException) { return false; } }
    /// <summary>Ends a PuTTY process that this test started.</summary>
    private static void End(int id) { try { using var process = Process.GetProcessById(id); if (process.ProcessName.StartsWith("putty", StringComparison.OrdinalIgnoreCase)) { process.Kill(); process.WaitForExit(3000); } } catch (Exception error) when (error is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception) { } }
    private static string ReadShared(string file)
    {
        if (!File.Exists(file)) return "";
        using var reader = new StreamReader(new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete)); return reader.ReadToEnd();
    }
    private static bool Inside(IntPtr root, IntPtr window) => ShortcutNative.GetAncestor(window, 2) == root;
    /// <summary>True when the window's picture has more than one colour, that is, WPF has drawn it.</summary>
    private static bool Drawn(IntPtr window)
    {
        if (!Native.GetWindowRect(window, out var area)) return false;
        int width = area.Right - area.Left, height = area.Bottom - area.Top;
        var screen = GetDC(IntPtr.Zero); var context = CreateCompatibleDC(screen); var bitmap = CreateCompatibleBitmap(screen, width, height); var old = SelectObject(context, bitmap);
        try
        {
            PrintWindow(window, context, 2); var colours = new HashSet<uint>();
            for (int x = 20; x < width - 20; x += 7) colours.Add(GetPixel(context, x, 52));
            for (int y = 40; y < height - 20; y += 7) colours.Add(GetPixel(context, 60, y));
            return colours.Count > 3;
        }
        finally { SelectObject(context, old); Native.DeleteObject(bitmap); DeleteDC(context); ReleaseDC(IntPtr.Zero, screen); }
    }

    private sealed class Loopback : IAsyncDisposable
    {
        private readonly TcpListener listener = new(IPAddress.Loopback, 0);
        private readonly List<TcpClient> clients = [];
        public Loopback() => listener.Start();
        public async Task<Terminal> OpenAsync(MainWindow window, string name, bool log = false)
        {
            var item = new Equipment { Name = name, Host = "127.0.0.1", Port = ((IPEndPoint)listener.LocalEndpoint).Port, UseX11 = false, LogSession = log };
            var accept = listener.AcceptTcpClientAsync(); var pane = await window.ConnectForTestAsync(item);
            var client = await accept.WaitAsync(TimeSpan.FromSeconds(10)); clients.Add(client);
            var terminal = new Terminal(pane, client); await terminal.SendAsync(name + "\r\nfixture$ "); await Settle(window); return terminal;
        }
        public ValueTask DisposeAsync() { foreach (var client in clients) client.Dispose(); listener.Stop(); return ValueTask.CompletedTask; }
    }
    private sealed class Terminal
    {
        private readonly TcpClient client; private readonly StringBuilder received = new();
        public SessionPane Pane { get; }
        public int Id { get; }
        public bool Connected => client.Connected;
        public Terminal(SessionPane pane, TcpClient client) { Pane = pane; Id = pane.Host.ProcessId!.Value; this.client = client; _ = Task.Run(ReadAsync); }
        public async Task SendAsync(string text) => await client.GetStream().WriteAsync(Encoding.ASCII.GetBytes(text));
        private async Task ReadAsync()
        {
            var buffer = new byte[4096];
            try { int count; while ((count = await client.GetStream().ReadAsync(buffer)) > 0) lock (received) received.Append(Encoding.Latin1.GetString(buffer, 0, count)); }
            catch (Exception error) when (error is IOException or ObjectDisposedException or InvalidOperationException) { }
        }
        public async Task ExpectAsync(string text)
        {
            bool Has() { lock (received) return received.ToString().Contains(text, StringComparison.Ordinal); }
            await Until(Has, 15); if (!Has()) throw new TimeoutException("Loopback terminal did not receive: " + text);
        }
    }

    [DllImport("gdi32.dll")] private static extern IntPtr CreateBitmap(int width, int height, uint planes, uint bits, IntPtr data);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateCompatibleDC(IntPtr context);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateCompatibleBitmap(IntPtr context, int width, int height);
    [DllImport("gdi32.dll")] private static extern IntPtr SelectObject(IntPtr context, IntPtr item);
    [DllImport("gdi32.dll")] private static extern bool DeleteDC(IntPtr context);
    [DllImport("gdi32.dll")] private static extern uint GetPixel(IntPtr context, int x, int y);
    [DllImport("user32.dll")] private static extern IntPtr GetDC(IntPtr window);
    [DllImport("user32.dll")] private static extern int ReleaseDC(IntPtr window, IntPtr context);
    [DllImport("user32.dll")] private static extern bool PrintWindow(IntPtr window, IntPtr context, uint flags);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr window);
}
