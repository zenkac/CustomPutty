using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Windows;
using System.Windows.Interop;

namespace EquipLink;

/// <summary>One terminal on its way to a new workspace process. The PuTTY process keeps running throughout.</summary>
internal sealed class SessionHandover
{
    /// <summary>Never holds a password; the new process reads it from the saved settings when it is needed.</summary>
    public Equipment Equipment { get; set; } = new();
    public bool Alive { get; set; }
    public int ProcessId { get; set; }
    public long ProcessStarted { get; set; }
    public long Window { get; set; }
    public long Style { get; set; }
    public long ExStyle { get; set; }
    public bool External { get; set; }
    public string? LogFile { get; set; }

    /// <summary>Last resort when no workspace takes the terminal: give PuTTY its own window back.</summary>
    public void ShowSeparately()
    {
        var window = new IntPtr(Window);
        if (!Alive || External || !Native.IsWindow(window)) return;
        Native.SetWindowPos(window, IntPtr.Zero, App.IsTesting ? -30000 : 120, App.IsTesting ? -30000 : 100, 1000, 700, 0x0020 | 0x0004 | 0x0010);
        Native.ShowWindow(window, App.IsTesting ? 4 : 5);
    }
}

/// <summary>What a new process needs to continue the workspace of one whose drawing has stopped.</summary>
internal sealed class WorkspaceHandover
{
    public List<SessionHandover> Sessions { get; set; } = [];
    public List<int> Slots { get; set; } = [];
    public int Active { get; set; } = -1;
    public int Zoomed { get; set; } = -1;
    public string Layout { get; set; } = "single";
    public string Mode { get; set; } = "terminal";
    public double ColumnRatio { get; set; } = .5;
    public double RowRatio { get; set; } = .5;
    public bool ShowingHome { get; set; }
    public bool FocusMode { get; set; }
    public bool SidebarVisible { get; set; } = true;
    public bool Maximized { get; set; }
    public bool Minimized { get; set; }
    public int[] Bounds { get; set; } = [];
    /// <summary>UTC ticks of recent recoveries, so a machine where drawing cannot work does not restart forever.</summary>
    public List<long> Recoveries { get; set; } = [];
    public string Ready { get; set; } = @"Local\EquipLink-Ready-" + Guid.NewGuid().ToString("N");
    [JsonIgnore] public int Kept => Sessions.Count(s => s.Alive);

    private const string Prefix = "handover-";
    public string Save()
    {
        Directory.CreateDirectory(AppPaths.Root);
        string path = Path.Combine(AppPaths.Root, Prefix + Guid.NewGuid().ToString("N") + ".json");
        File.WriteAllText(path, JsonSerializer.Serialize(this));
        return path;
    }
    /// <summary>Reads and removes the file. Only files this program wrote to its own data folder are accepted.</summary>
    public static WorkspaceHandover? Take(string path)
    {
        try
        {
            path = Path.GetFullPath(path);
            if (!string.Equals(Path.GetDirectoryName(path), Path.GetFullPath(AppPaths.Root), StringComparison.OrdinalIgnoreCase) || !Path.GetFileName(path).StartsWith(Prefix, StringComparison.Ordinal)) return null;
            string text = File.ReadAllText(path); File.Delete(path);
            return JsonSerializer.Deserialize<WorkspaceHandover>(text);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException or ArgumentException or NotSupportedException) { return null; }
    }
    /// <summary>Tells the old process that this one now owns the terminals.</summary>
    public void SignalReady()
    {
        if (EventWaitHandle.TryOpenExisting(Ready, out var ready)) using (ready) ready.Set();
    }
}

public sealed partial class MainWindow
{
    private const int RecoveryLimit = 3;
    private static readonly TimeSpan RecoveryPeriod = TimeSpan.FromMinutes(10);
    private List<long> recoveries = [];
    private bool handingOver;

    /// <summary>
    /// WPF cannot draw in this process any more. Continue in a new one: the terminals are separate
    /// PuTTY processes and stay connected, only the window around them is replaced.
    /// </summary>
    internal async void RecoverFromRenderFailure()
    {
        try
        {
            if (closingTransfers || closeConfirmed) return;
            if (ftpQueue.HasPending)
            {
                bool now = Dialogs.Native("화면 표시가 멈춰 창을 새로 열어야 합니다. 열린 터미널은 연결된 채로 유지됩니다.\n\n진행 중인 FTP 전송이 있습니다. 전송을 취소하고 지금 새로 열까요?\n\n예: 전송을 취소하고 지금 열기\n아니요: 전송이 끝나면 자동으로 열기", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) == MessageBoxResult.Yes;
                if (now) { ftpSession.Disconnect(); ftpQueue.CancelAll(); }
                await ftpQueue.WaitForIdleAsync();
                if (closingTransfers || closeConfirmed) return; // Closed by the user in the meantime.
            }
            long since = (DateTime.UtcNow - RecoveryPeriod).Ticks;
            recoveries = recoveries.Where(ticks => ticks > since).ToList();
            if (recoveries.Count >= RecoveryLimit && Dialogs.Native("화면 표시가 반복해서 멈추고 있습니다. 창을 다시 열어 볼까요?\n\n열린 터미널은 연결된 채로 유지됩니다.", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.Yes) != MessageBoxResult.Yes) { RenderRecovery.Postponed(); return; }
            await HandOverAsync();
        }
        catch (Exception error)
        {
            Dialogs.Native("창을 새로 열지 못했습니다.\n" + error.Message, MessageBoxButton.OK, MessageBoxImage.Warning);
            RenderRecovery.Postponed();
        }
    }

    /// <summary>Starts the replacement process and ends this one once the terminals have moved.</summary>
    /// <param name="start">Tests replace the launch.</param>
    /// <param name="exit">Tests keep this process alive.</param>
    /// <returns>True when the new process took over.</returns>
    internal async Task<bool> HandOverAsync(Func<string, Process?>? start = null, bool exit = true)
    {
        if (handingOver) return false;
        handingOver = true;
        statusTimer.Stop(); shortcuts?.Dispose(); shortcuts = null;
        var relays = new List<Task>();
        var state = ReleaseWorkspace(relays);
        using var ready = new EventWaitHandle(false, EventResetMode.ManualReset, state.Ready);
        string? file = null; Process? next = null; bool moved = false;
        try
        {
            file = state.Save();
            // The new process waits for this name; it is the one-workspace-per-data-folder guard.
            (Application.Current as App)?.ReleaseInstance();
            next = (start ?? StartReplacement)(file);
            if (next != null)
            {
                AllowSetForegroundWindow(next.Id);
                var process = next;
                moved = await Task.Run(() =>
                {
                    var deadline = DateTime.UtcNow.AddSeconds(45);
                    while (DateTime.UtcNow < deadline)
                    {
                        if (ready.WaitOne(200)) return true;
                        if (process.HasExited) return ready.WaitOne(0);
                    }
                    return false;
                });
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception or InvalidOperationException) { moved = false; }
        if (!moved)
        {
            try { if (next is { HasExited: false }) next.Kill(); } catch (Exception error) when (error is InvalidOperationException or System.ComponentModel.Win32Exception) { }
            try { if (file != null) File.Delete(file); } catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
            foreach (var session in state.Sessions) session.ShowSeparately();
        }
        next?.Dispose();
        if (!exit) return moved;
        foreach (var source in PresentationSource.CurrentSources.OfType<HwndSource>().ToArray()) if (!source.IsDisposed) Native.ShowWindow(source.Handle, 0);
        if (!moved) Dialogs.Native("화면 표시가 멈춰 창을 새로 열려고 했지만 실패했습니다.\n\n" + (state.Kept > 0 ? $"열린 터미널 {state.Kept}개는 끊지 않고 별도 PuTTY 창으로 남겨 두었습니다.\n" : "") + Product.Name + "를 다시 실행해 주세요.", MessageBoxButton.OK, MessageBoxImage.Warning);
        ftpQueue.Dispose(); ftpSession.Dispose(); RenderRecovery.Uninstall();
        // A Telnet login with "save the output log" writes that log through this process. Stay behind,
        // hidden, until those terminals close so that no equipment log ends early.
        if (moved && relays.Count > 0) await Task.WhenAll(relays);
        Environment.Exit(0);
        return moved;
    }

    private static Process? StartReplacement(string file)
    {
        var info = new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = false };
        info.ArgumentList.Add("--resume"); info.ArgumentList.Add(file);
        return Process.Start(info);
    }

    /// <summary>Records the workspace and lets go of every terminal without closing it.</summary>
    private WorkspaceHandover ReleaseWorkspace(List<Task> relays)
    {
        var state = new WorkspaceHandover
        {
            Slots = slots.Select(p => sessions.IndexOf(p)).ToList(), Active = active == null ? -1 : sessions.IndexOf(active), Zoomed = zoomed == null ? -1 : sessions.IndexOf(zoomed),
            Layout = layout, Mode = ftpMode ? "ftp" : viMode ? "vi" : "terminal", ShowingHome = showingHome, FocusMode = focusMode, SidebarVisible = sidebarVisible,
            Recoveries = [.. recoveries, DateTime.UtcNow.Ticks]
        };
        if (workspace.ColumnDefinitions.Count == 3) state.ColumnRatio = Ratio(workspace.ColumnDefinitions[0].ActualWidth, workspace.ColumnDefinitions[2].ActualWidth);
        if (workspace.RowDefinitions.Count == 3) state.RowRatio = Ratio(workspace.RowDefinitions[0].ActualHeight, workspace.RowDefinitions[2].ActualHeight);
        // Ask Windows: WPF's own position is stale when a move failed halfway through.
        var placement = new WINDOWPLACEMENT { Length = Marshal.SizeOf<WINDOWPLACEMENT>() };
        if (GetWindowPlacement(new WindowInteropHelper(this).Handle, ref placement))
        {
            state.Maximized = placement.ShowCommand == 3; state.Minimized = placement.ShowCommand == 2;
            var area = placement.Normal; state.Bounds = [area.Left, area.Top, area.Right, area.Bottom];
        }
        foreach (var pane in sessions)
        {
            var item = pane.Host.Release(relays) ?? new SessionHandover();
            item.Equipment = pane.Equipment.Copy(); item.Equipment.EncryptedPassword = null;
            state.Sessions.Add(item);
            pane.Sftp.Dispose();
        }
        return state;
        static double Ratio(double first, double second) => first + second < 1 ? .5 : Math.Clamp(first / (first + second), .1, .9);
    }

    /// <summary>Places this window where the old one was. Call before it is shown.</summary>
    internal void PrepareResume(WorkspaceHandover state)
    {
        recoveries = state.Recoveries ?? [];
        if (state.Bounds is { Length: 4 } area && area[2] - area[0] > 100 && area[3] - area[1] > 100)
        {
            WindowStartupLocation = WindowStartupLocation.Manual;
            SourceInitialized += (_, _) =>
            {
                var placement = new WINDOWPLACEMENT { Length = Marshal.SizeOf<WINDOWPLACEMENT>(), ShowCommand = 0, Normal = new Native.RECT { Left = area[0], Top = area[1], Right = area[2], Bottom = area[3] } };
                SetWindowPlacement(new WindowInteropHelper(this).Handle, ref placement);
            };
        }
        if (state.Minimized) { WindowState = WindowState.Minimized; ShowActivated = false; }
        else if (state.Maximized) WindowState = WindowState.Maximized;
    }

    /// <summary>Rebuilds the tabs and split view and embeds the running PuTTY windows again.</summary>
    internal async Task<int> ResumeAsync(WorkspaceHandover state)
    {
        int kept = 0, failed = 0;
        foreach (var item in state.Sessions)
        {
            var pane = CreatePane(item.Equipment); pane.Visibility = Visibility.Collapsed;
            sessions.Add(pane); workspace.Children.Add(pane);
        }
        layout = state.Layout is "columns" or "rows" or "grid" ? state.Layout : "single";
        SessionPane? At(int index) => index >= 0 && index < sessions.Count ? sessions[index] : null;
        foreach (int index in state.Slots.Distinct()) if (At(index) is { } pane && slots.Count < Capacity) slots.Add(pane);
        active = At(state.Active) ?? slots.FirstOrDefault(); zoomed = At(state.Zoomed);
        sidebarVisible = state.SidebarVisible; focusMode = state.FocusMode; ApplyChrome();
        showingHome = state.ShowingHome || slots.Count == 0;
        if (showingHome) ShowHome();
        else { splitRatios[zoomed != null ? "single" : layout] = (state.ColumnRatio, state.RowRatio); ApplyLayout(); }
        for (int i = 0; i < state.Sessions.Count; i++)
        {
            var item = state.Sessions[i];
            if (!item.Alive) { sessions[i].ShowEnded("세션이 종료되어 있었습니다 · 터미널 메뉴에서 재연결할 수 있습니다"); continue; }
            try { await sessions[i].AdoptAsync(item); kept++; }
            catch (Exception error) when (error is InvalidOperationException or ArgumentException or TimeoutException or System.ComponentModel.Win32Exception)
            {
                failed++; item.ShowSeparately(); sessions[i].ShowEnded("터미널을 이 창으로 옮기지 못했습니다 · " + error.Message);
            }
        }
        // Not signalled when something above threw: the old process then shows the terminals itself.
        state.SignalReady();
        RenderRecovery.Log($"workspace continued in a new process: {kept} terminals kept, {failed} left in windows of their own");
        if (state.Mode is "ftp" or "vi") SetWorkMode(state.Mode);
        RebuildTabs(); RefreshTerminalViewports();
        if (!showingHome && TerminalMode) FocusActive();
        SetStatus("화면 표시가 멈춰 창을 새로 열었습니다" + (kept > 0 ? $" · 터미널 {kept}개는 연결된 채로 유지했습니다" : "") + (failed > 0 ? $" · {failed}개는 별도 PuTTY 창으로 남겨 두었습니다" : "") + (state.Mode == "ftp" ? " · FTP는 다시 연결해 주세요" : ""));
        return kept;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WINDOWPLACEMENT { public int Length, Flags, ShowCommand; public Native.POINT Minimum, Maximum; public Native.RECT Normal; }
    [DllImport("user32.dll")] private static extern bool GetWindowPlacement(IntPtr window, ref WINDOWPLACEMENT placement);
    [DllImport("user32.dll")] private static extern bool SetWindowPlacement(IntPtr window, ref WINDOWPLACEMENT placement);
    [DllImport("user32.dll")] private static extern bool AllowSetForegroundWindow(int process);
}
