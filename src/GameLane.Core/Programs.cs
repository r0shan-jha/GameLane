using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;

namespace GameLane;

/// <summary>Finds programs on this PC and gives each one a key that survives updates.</summary>
internal static partial class Programs
{
    static readonly string WindowsFolder = Environment.GetFolderPath(Environment.SpecialFolder.Windows) + "\\";

    /// <summary>
    /// The path in lower case with version numbers replaced by *.
    /// Discord and Store apps move to a new folder with every update.
    /// </summary>
    public static string Key(string path) => VersionNumber().Replace(path.ToLowerInvariant(), "*");

    [GeneratedRegex(@"\d+(\.\d+)+")]
    private static partial Regex VersionNumber();

    /// <summary>The files that match a key now. Falls back to the last known path when a folder cannot be listed.</summary>
    public static List<string> Resolve(string key, string lastPath)
    {
        var found = new List<string>();
        try
        {
            var parts = key.Split('\\');
            IEnumerable<string> folders = [parts[0] + "\\"];
            foreach (var part in parts[1..^1])
                folders = folders.SelectMany(f => part.Contains('*')
                    ? Directory.EnumerateDirectories(f, part)
                    : Directory.Exists(Path.Combine(f, part)) ? [Path.Combine(f, part)] : Array.Empty<string>()).ToList();
            foreach (var folder in folders)
                found.AddRange(parts[^1].Contains('*')
                    ? Directory.EnumerateFiles(folder, parts[^1])
                    : File.Exists(Path.Combine(folder, parts[^1])) ? [Path.Combine(folder, parts[^1])] : []);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        if (found.Count == 0 && File.Exists(lastPath)) found.Add(lastPath);
        return found;
    }

    /// <summary>
    /// Parts of Windows are left out of the list. Many Windows services share svchost.exe,
    /// so allowing it would also allow Windows Update.
    /// </summary>
    public static bool IsPartOfWindows(string path) => path.StartsWith(WindowsFolder, StringComparison.OrdinalIgnoreCase);

    public static string DisplayName(string path)
    {
        try
        {
            var name = FileVersionInfo.GetVersionInfo(path).FileDescription?.Trim();
            if (!string.IsNullOrEmpty(name)) return name;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        return Path.GetFileNameWithoutExtension(path);
    }

    /// <summary>Running programs that have a window or an internet connection. The value says whether it is connected.</summary>
    public static Dictionary<string, bool> Running()
    {
        var online = ConnectedProcesses();
        var result = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        foreach (var process in Process.GetProcesses())
            using (process)
            {
                var connected = online.Contains(process.Id);
                if (!connected && !HasWindow(process)) continue;
                if (PathOf(process.Id) is not { } path || IsPartOfWindows(path)) continue;
                result[path] = connected || result.GetValueOrDefault(path);
            }
        return result;
    }

    /// <summary>Turns \device\harddiskvolume3\x.exe into C:\x.exe.</summary>
    public static string? FromDevicePath(string devicePath)
    {
        var buffer = new char[1024];
        foreach (var drive in Environment.GetLogicalDrives())
        {
            var letter = drive.TrimEnd('\\');
            if (QueryDosDevice(letter, buffer, buffer.Length) == 0) continue;
            var device = new string(buffer, 0, Array.IndexOf(buffer, '\0')) + "\\";
            if (devicePath.StartsWith(device, StringComparison.OrdinalIgnoreCase)) return letter + "\\" + devicePath[device.Length..];
        }
        return null;
    }

    static bool HasWindow(Process process)
    {
        try { return process.MainWindowHandle != 0; }
        catch (InvalidOperationException) { return false; } // it has just closed
    }

    public static string? PathOf(int processId)
    {
        const uint queryLimitedInformation = 0x1000;
        var handle = OpenProcess(queryLimitedInformation, false, processId);
        if (handle == 0) return null;
        var path = new StringBuilder(1024);
        var size = path.Capacity;
        var ok = QueryFullProcessImageName(handle, 0, path, ref size);
        CloseHandle(handle);
        return ok ? path.ToString() : null;
    }

    static HashSet<int> ConnectedProcesses()
    {
        var result = new HashSet<int>();
        // Sizes and offsets of MIB_TCPROW_OWNER_PID and MIB_TCP6ROW_OWNER_PID
        Read(AddressFamily.InterNetwork, 24, 12, 4, 20);
        Read(AddressFamily.InterNetworkV6, 56, 24, 16, 52);
        return result;

        void Read(AddressFamily family, int rowSize, int remote, int addressSize, int pid)
        {
            const int ownerPidConnections = 4;
            var size = 0;
            GetExtendedTcpTable(null, ref size, false, (int)family, ownerPidConnections, 0);
            size += 8192; // room for connections that open between the two calls
            var table = new byte[size];
            if (GetExtendedTcpTable(table, ref size, false, (int)family, ownerPidConnections, 0) != 0) return;
            var rows = BitConverter.ToInt32(table, 0);
            for (var i = 0; i < rows; i++)
            {
                var row = table.AsSpan(4 + i * rowSize, rowSize);
                var address = new IPAddress(row.Slice(remote, addressSize));
                if (address.IsIPv4MappedToIPv6) address = address.MapToIPv4();
                if (!IPAddress.IsLoopback(address)) result.Add(BitConverter.ToInt32(row[pid..]));
            }
        }
    }

    [DllImport("iphlpapi.dll")]
    static extern uint GetExtendedTcpTable(byte[]? table, ref int size, bool sort, int family, int tableClass, int reserved);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    static extern int QueryDosDevice(string name, char[] target, int size);
    [DllImport("kernel32.dll")]
    static extern nint OpenProcess(uint access, bool inherit, int processId);
    [DllImport("kernel32.dll")]
    static extern bool CloseHandle(nint handle);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    static extern bool QueryFullProcessImageName(nint process, int flags, StringBuilder path, ref int size);
}
