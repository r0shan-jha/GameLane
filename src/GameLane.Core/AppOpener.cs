using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace GameLane;

/// <summary>An app that GameLane closed. Store apps have an id and cannot start from their path.</summary>
internal sealed record ClosedApp(string Key, string Path, string? StoreId);

/// <summary>
/// Opens apps through the Windows desktop, as a double-click there does.
/// GameLane has admin rights, and an app that it started itself would get them too.
/// </summary>
internal static class AppOpener
{
    /// <returns>The apps that could not be opened.</returns>
    public static List<ClosedApp> Open(IEnumerable<ClosedApp> apps)
    {
        var failed = new List<ClosedApp>();
        var running = RunningKeys();
        foreach (var app in apps.Where(a => !running.Contains(a.Key))) // the user may have opened it already
            try
            {
                var target = app.StoreId is { } id ? @"shell:AppsFolder\" + id
                    : Programs.Resolve(app.Key, app.Path).FirstOrDefault() ?? throw new FileNotFoundException(app.Path);
                OpenFromDesktop(target, app.StoreId is null ? System.IO.Path.GetDirectoryName(target)! : "");
            }
            catch (Exception e) when (e is COMException or IOException or InvalidOperationException or Microsoft.CSharp.RuntimeBinder.RuntimeBinderException)
            {
                failed.Add(app);
            }
        return failed;
    }

    static void OpenFromDesktop(string target, string folder)
    {
        const int desktop = 8, needObject = 1, minimizedWithoutFocus = 7;
        dynamic windows = Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("9BA05972-F6A8-11CF-A442-00A0C90A8F39"))!)!;
        // Without a desktop the app stays closed. Starting it from here would give it admin rights.
        dynamic window = windows.FindWindowSW(0, "", desktop, out int _, needObject) ?? throw new InvalidOperationException("Windows has no desktop.");
        window.Document.Application.ShellExecute(target, "", folder, "open", minimizedWithoutFocus);
    }

    static HashSet<string> RunningKeys()
    {
        var keys = new HashSet<string>();
        foreach (var process in Process.GetProcesses())
            using (process)
                if (Programs.PathOf(process.Id) is { } path) keys.Add(Programs.Key(path));
        return keys;
    }

    /// <returns>The id that starts a Store app, or null for other apps.</returns>
    public static string? StoreId(Process process)
    {
        try
        {
            var size = 512;
            var id = new StringBuilder(size);
            return GetApplicationUserModelId(process.Handle, ref size, id) == 0 ? id.ToString() : null;
        }
        catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception) { return null; }
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    static extern int GetApplicationUserModelId(nint process, ref int size, StringBuilder id);
}
