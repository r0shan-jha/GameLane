using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace GameLane;

/// <summary>An app that is open now and that the user may want closed during a game.</summary>
internal sealed record OpenApp(string Key, string Path, double Megabytes);

/// <summary>
/// Finds open apps and asks them to close. It never ends an app by force,
/// so an app that asks the user to save stays open.
/// </summary>
internal static class AppCloser
{
    static readonly TimeSpan WindowTime = TimeSpan.FromSeconds(5), TrayTime = TimeSpan.FromSeconds(8);

    static readonly HashSet<string> Extras = ["File sync", "Music and video", "Downloads", "Live wallpaper", "Browser or app updater"];
    // Closing these can change the picture settings, or break the app that they are part of.
    static readonly HashSet<string> Kept = ["Graphics driver tools", "Windows antivirus", "Web page inside another app"];
    static readonly string[] DriverFolders = [@"\AMD\CNext\", @"\NVIDIA Corporation\"];

    /// <summary>True for kinds of apps that a game does not need and that rarely hold unsaved work.</summary>
    public static bool IsExtra(string path) => KnownPrograms.Kind(path) is { } kind && Extras.Contains(kind);

    /// <param name="keepLaunchers">True when the game may need its launcher, such as Steam.</param>
    public static bool CanClose(string path, IReadOnlySet<string> gamePrograms, bool keepLaunchers) =>
        !Programs.IsPartOfWindows(path)
        && !gamePrograms.Contains(path)
        && !DriverFolders.Any(f => path.Contains(f, StringComparison.OrdinalIgnoreCase))
        && !string.Equals(path, Environment.ProcessPath, StringComparison.OrdinalIgnoreCase)
        && KnownPrograms.Kind(path) is var kind
        && !(kind is not null && Kept.Contains(kind))
        && !(keepLaunchers && kind == "Game launcher");

    /// <summary>Apps of this user that have a window, also if it is hidden because the app sits in the tray.</summary>
    public static List<OpenApp> Find(Func<string, bool> canClose)
    {
        var withWindow = Windows().Select(w => w.ProcessId).ToHashSet();
        return MyProcesses(canClose).GroupBy(p => p.Key)
            .Where(app => app.Any(p => withWindow.Contains(p.Id)))
            .Select(app => new OpenApp(app.Key, app.First().Path, app.Sum(p => p.Megabytes))).ToList();
    }

    /// <summary>Asks the apps with these keys to close, all at the same time.</summary>
    /// <returns>The apps that closed, and the keys of the apps that are still open.</returns>
    public static (List<ClosedApp> Closed, List<string> Open) Close(IEnumerable<string> keys, Func<string, bool> canClose)
    {
        var wanted = keys.ToHashSet();
        var apps = MyProcesses(canClose).Where(p => wanted.Contains(p.Key)).GroupBy(p => p.Key).ToList();
        // Each app needs its own thread, because Windows waits for an app that is slow to answer.
        var done = apps.Select(app => Task.Factory.StartNew(() =>
        {
            var ids = app.Select(p => p.Id).ToHashSet();
            var closed = new ClosedApp(app.Key, app.First().Path, StoreId(ids)); // the id is gone once the app has closed
            return (App: closed, Closed: CloseApp(ids));
        }, TaskCreationOptions.LongRunning)).ToArray();
        Task.WaitAll(done);
        return (done.Where(d => d.Result.Closed).Select(d => d.Result.App).ToList(), done.Where(d => !d.Result.Closed).Select(d => d.Result.App.Key).ToList());
    }

    static string? StoreId(IEnumerable<int> ids)
    {
        foreach (var process in ids.Select(Open).OfType<Process>())
            using (process)
                if (AppOpener.StoreId(process) is { } id) return id;
        return null;
    }

    static bool CloseApp(HashSet<int> ids)
    {
        var processes = ids.Select(Open).OfType<Process>().ToList();
        try
        {
            // The same message as a click on the X. Some apps skip their question about saving if they get WM_CLOSE instead.
            foreach (var window in Windows().Where(w => w.IsMain && ids.Contains(w.ProcessId))) PostMessage(window.Handle, WM_SYSCOMMAND, SC_CLOSE, 0);
            var clock = Stopwatch.StartNew();
            while (AnyRunning() && AnyMainWindow() && clock.Elapsed < WindowTime) Thread.Sleep(100);
            if (!AnyRunning()) return true;
            if (AnyMainWindow()) return false; // it probably asks the user something

            // Many apps only hide in the tray. Windows can ask them to end, as it does before an update.
            AskToEnd(processes);
            clock.Restart();
            while (AnyRunning() && clock.Elapsed < TimeSpan.FromSeconds(2)) Thread.Sleep(100);
            return !AnyRunning();
        }
        finally { foreach (var process in processes) process.Dispose(); }

        bool AnyRunning() => processes.Any(IsRunning);
        bool AnyMainWindow() => Windows().Any(w => w.IsMain && ids.Contains(w.ProcessId));
    }

    /// <summary>Uses the Restart Manager, which setup programs use to close apps. Without its force option it only asks.</summary>
    static void AskToEnd(List<Process> processes)
    {
        var targets = new List<RM_UNIQUE_PROCESS>();
        foreach (var process in processes)
            try { targets.Add(new() { Id = process.Id, Started = process.StartTime.ToFileTimeUtc() }); }
            catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception) { } // it has just closed
        if (targets.Count == 0 || RmStartSession(out var session, 0, new StringBuilder(33)) != 0) return;
        try
        {
            if (RmRegisterResources(session, 0, 0, (uint)targets.Count, [.. targets], 0, 0) != 0) return;
            uint count = 0;
            RmGetList(session, out _, ref count, 0, out _); // this fills the list that RmShutdown works on
            using var limit = new Timer(_ => RmCancelCurrentTask(session), null, TrayTime, Timeout.InfiniteTimeSpan);
            RmShutdown(session, 0, 0);
        }
        finally { RmEndSession(session); }
    }

    static Process? Open(int id)
    {
        try { return Process.GetProcessById(id); }
        catch (ArgumentException) { return null; } // it has just closed
    }

    static bool IsRunning(Process process)
    {
        try { return !process.HasExited; }
        catch (System.ComponentModel.Win32Exception) { return true; } // it does not let GameLane look
    }

    static List<(int Id, string Key, string Path, double Megabytes)> MyProcesses(Func<string, bool> canClose)
    {
        using var me = Process.GetCurrentProcess();
        var result = new List<(int, string, string, double)>();
        foreach (var process in Process.GetProcesses())
            using (process)
                try
                {
                    // Services run in session 0. Other sessions belong to other users.
                    if (process.SessionId != me.SessionId || Programs.PathOf(process.Id) is not { } path || !canClose(path)) continue;
                    result.Add((process.Id, Programs.Key(path), path, process.PrivateMemorySize64 / 1048576.0));
                }
                catch (InvalidOperationException) { } // it has just closed
        return result;
    }

    /// <summary>All top windows. A main window is one that the user sees, minimized or not.</summary>
    static List<(nint Handle, int ProcessId, bool IsMain)> Windows()
    {
        const int owner = 4, extendedStyle = -20, toolWindow = 0x80;
        var result = new List<(nint, int, bool)>();
        var name = new StringBuilder(64);
        EnumWindows((window, _) =>
        {
            // Windows adds these text input windows to every program.
            if (GetClassName(window, name, name.Capacity) > 0 && name.ToString() is "IME" or "MSCTFIME UI") return true;
            GetWindowThreadProcessId(window, out var id);
            result.Add((window, id, IsWindowVisible(window) && GetWindow(window, owner) == 0 && (GetWindowLong(window, extendedStyle) & toolWindow) == 0));
            return true;
        }, 0);
        return result;
    }

    const uint WM_SYSCOMMAND = 0x112;
    const nint SC_CLOSE = 0xF060;

    delegate bool WindowFound(nint window, nint parameter);

    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    struct RM_UNIQUE_PROCESS { public int Id; public long Started; }

    [DllImport("user32.dll")]
    static extern bool EnumWindows(WindowFound found, nint parameter);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    static extern int GetClassName(nint window, StringBuilder name, int size);
    [DllImport("user32.dll")]
    static extern uint GetWindowThreadProcessId(nint window, out int processId);
    [DllImport("user32.dll")]
    static extern bool IsWindowVisible(nint window);
    [DllImport("user32.dll")]
    static extern nint GetWindow(nint window, int which);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongW")]
    static extern int GetWindowLong(nint window, int index);
    [DllImport("user32.dll", EntryPoint = "PostMessageW")]
    static extern bool PostMessage(nint window, uint message, nint w, nint l);

    [DllImport("rstrtmgr.dll", CharSet = CharSet.Unicode)]
    static extern int RmStartSession(out uint session, int flags, StringBuilder key);
    [DllImport("rstrtmgr.dll")]
    static extern int RmRegisterResources(uint session, uint files, nint fileNames, uint processes, RM_UNIQUE_PROCESS[] targets, uint services, nint serviceNames);
    [DllImport("rstrtmgr.dll")]
    static extern int RmGetList(uint session, out uint needed, ref uint count, nint list, out uint restartReasons);
    [DllImport("rstrtmgr.dll")]
    static extern int RmShutdown(uint session, uint flags, nint progress);
    [DllImport("rstrtmgr.dll")]
    static extern int RmCancelCurrentTask(uint session);
    [DllImport("rstrtmgr.dll")]
    static extern int RmEndSession(uint session);
}
