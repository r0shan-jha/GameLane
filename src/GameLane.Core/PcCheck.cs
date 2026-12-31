using System.Diagnostics.Eventing.Reader;
using System.Globalization;
using System.Management;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using Microsoft.Win32;
using Windows.ApplicationModel.Store.Preview.InstallControl;
using Windows.System.Power;

namespace GameLane;

/// <summary>The order is the order on the page.</summary>
internal enum CheckLevel { Fix, Look, Unknown, Good }

/// <param name="Link">A settings page, web page or Windows tool that opens from the row's button.</param>
internal sealed record Check(CheckLevel Level, string Title, string Detail, string? LinkText = null, string? Link = null);

/// <summary>Looks for things that can lower FPS. It only reports. It never changes a setting or stops a program.</summary>
internal static class PcCheck
{
    const int EventDays = 30;

    public static async Task<List<Check>> Run()
    {
        var checks = new (string Title, Func<Check> Run)[]
        {
            ("Power", Power), ("Power mode", PowerMode), ("Processor speed", ProcessorSpeed), ("Graphics driver", GraphicsDriver),
            ("Devices", Devices), ("Windows Update", WindowsUpdate), ("Store app updates", StoreUpdates), ("Sudden shutdowns", Shutdowns),
            ("Hardware errors", HardwareErrors), ("Graphics driver crashes", GraphicsCrashes), ("Screen refresh rate", RefreshRate),
            ("Memory", Memory), ("Drive space", DriveSpace), ("Background recording", Recording), ("Network", Network),
        };
        var results = await Task.WhenAll(checks.Select(async c =>
        {
            try { return await Task.Run(c.Run).WaitAsync(TimeSpan.FromSeconds(30)); }
            // One failed check must not hide the others, whatever went wrong in it.
            catch (Exception e) { return new Check(CheckLevel.Unknown, c.Title, "This could not be checked. " + (e is TimeoutException ? "Windows did not answer in 30 seconds." : e.Message)); }
        }));
        return results.OrderBy(r => r.Level).ToList();
    }

    static Check Power()
    {
        const string title = "Power", link = "ms-settings:powersleep";
        if (Battery.Read() is not { } battery)
            return new(CheckLevel.Good, title, "This PC runs on wall power and has no battery.");
        if (!battery.PluggedIn)
            return new(CheckLevel.Fix, title, $"The charger is not connected. Laptops slow down on battery, which is at {battery.Percent:0}%.", "Power settings", link);
        if (PowerManager.PowerSupplyStatus == PowerSupplyStatus.Inadequate)
            return new(CheckLevel.Fix, title, "Windows says that this charger is too weak for the PC. Use the charger that came with it.", "Power settings", link);
        if (battery.Watts < 0)
            return new(CheckLevel.Fix, title, $"The charger is connected, but the battery still drains at {-battery.Watts:0} W. The charger may be too weak.", "Power settings", link);
        return new(CheckLevel.Good, title, $"The charger is connected and the battery is at {battery.Percent:0}%.");
    }

    static Check PowerMode()
    {
        const string title = "Power mode", link = "ms-settings:powersleep";
        var powerSaver = new Guid("a1841308-3541-4fab-bc81-f71556f20b4a");
        var efficiency = new Guid("961cc777-2547-4f9d-8174-7d86181b8a7a");
        var processor = new Guid("54533251-82be-4824-96c1-47b60b740d00");
        var maximum = new Guid("bc5038f7-23e0-4960-96da-33abaf5935ec");

        if (GetSystemPowerStatus(out var status) && status.Saver == 1)
            return new(CheckLevel.Fix, title, "Energy saver is on, which slows the PC. Turn it off before you play.", "Power settings", link);
        if (PowerGetActiveScheme(0, out var pointer) != 0) throw new InvalidOperationException("Windows did not return the power plan.");
        var plan = Marshal.PtrToStructure<Guid>(pointer);
        LocalFree(pointer);
        if (plan == powerSaver || PowerGetEffectiveOverlayScheme(out var mode) == 0 && mode == efficiency)
            return new(CheckLevel.Fix, title, "Windows is set to save power, which slows the PC. Choose Balanced or Best performance.", "Power settings", link);
        if (PowerReadACValueIndex(0, plan, processor, maximum, out var limit) == 0 && limit < 100)
            return new(CheckLevel.Fix, title, $"The power plan limits the processor to {limit}%. Set the maximum processor state to 100%.", "Power plans", "powercfg.cpl");
        return new(CheckLevel.Good, title, "Windows is not set to save power.");
    }

    static Check ProcessorSpeed()
    {
        const string title = "Processor speed";
        using var pdh = new Pdh();
        var counter = pdh.Add(@"\Processor Information(_Total)\% Performance Limit");
        pdh.Collect();
        Thread.Sleep(1000);
        pdh.Collect();
        if (pdh.Read(counter) is [{ Value: < 99 } now, ..])
            return new(CheckLevel.Fix, title, $"The PC is holding the processor at {now.Value:0}% of its speed now. Heat, a weak charger or a power setting can cause this.");
        var slowed = Events("Microsoft-Windows-Kernel-Processor-Power", "EventID=37");
        return slowed.Count > 0
            ? new(CheckLevel.Look, title, $"The PC slowed the processor {Times(slowed.Count)} in {EventDays} days, last on {Date(slowed[0].Time)}. Heat or a weak charger can cause this.")
            : new(CheckLevel.Good, title, $"Nothing slowed the processor in the last {EventDays} days.");
    }

    static Check GraphicsDriver()
    {
        const string title = "Graphics driver";
        var cards = Wmi("SELECT Name, DriverVersion, DriverDate, PNPDeviceID FROM Win32_VideoController")
            .Select(c => (Name: $"{c["Name"]}", Version: $"{c["DriverVersion"]}", Date: $"{c["DriverDate"]}", Id: $"{c["PNPDeviceID"]}"))
            .Where(c => c.Id.StartsWith("PCI", StringComparison.OrdinalIgnoreCase)).ToList();
        if (cards.Count == 0) throw new InvalidOperationException("No graphics card was found.");
        // A PC with two graphics chips runs games on the separate card.
        var card = cards.OrderByDescending(c => c.Name.Contains("NVIDIA") || c.Name.Contains("Radeon RX") || c.Name.Contains("Arc")).First();
        if (card.Name.Contains("Basic Display"))
            return new(CheckLevel.Fix, title, "Windows uses its basic driver, so games will be very slow. Install the driver from the maker of the graphics card.", "Device Manager", "devmgmt.msc");
        var (maker, link) = card.Name.Contains("NVIDIA") ? ("NVIDIA", "https://www.nvidia.com/en-us/drivers/")
            : card.Name.Contains("Intel") ? ("Intel", "https://www.intel.com/content/www/us/en/download-center/home.html")
            : ("AMD", "https://www.amd.com/en/support/download/drivers.html");
        if (!DateTime.TryParseExact(card.Date.Length >= 8 ? card.Date[..8] : "", "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
            return new(CheckLevel.Unknown, title, $"{card.Name} has driver {card.Version}, but Windows does not know its date.", $"{maker} drivers", link);
        var days = (DateTime.Today - date).Days;
        return days > 180
            ? new(CheckLevel.Look, title, $"The {card.Name} driver is {days / 30} months old. {maker} probably has a newer one.", $"{maker} drivers", link)
            : new(CheckLevel.Good, title, $"The {card.Name} driver is from {Date(date)}. Only {maker}'s site can say whether a newer one is out.", $"{maker} drivers", link);
    }

    static Check Devices()
    {
        const string title = "Devices";
        const int turnedOffByUser = 22, notConnected = 45;
        var broken = Wmi($"SELECT Name, ConfigManagerErrorCode FROM Win32_PnPEntity WHERE ConfigManagerErrorCode <> 0 AND ConfigManagerErrorCode <> {turnedOffByUser} AND ConfigManagerErrorCode <> {notConnected}")
            .Select(d => $"{d["Name"] ?? "Unknown device"}").ToList();
        return broken.Count > 0
            ? new(CheckLevel.Fix, title, $"{Count(broken.Count, "device has", "devices have")} a driver problem: {List(broken)}.", "Device Manager", "devmgmt.msc")
            : new(CheckLevel.Good, title, "Windows reports no device with a driver problem.");
    }

    static Check WindowsUpdate()
    {
        const string title = "Windows Update", button = "Windows Update", link = "ms-settings:windowsupdate";
        if (Com("Microsoft.Update.Installer").IsBusy)
            return new(CheckLevel.Fix, title, "Windows is installing updates now. Wait until it finishes before you play.", button, link);
        if (Com("Microsoft.Update.SystemInfo").RebootRequired)
            return new(CheckLevel.Look, title, "Windows needs a restart to finish an update. Restart before you play.", button, link);

        // Offline: this reads what Windows already knows and downloads nothing.
        var searcher = Com("Microsoft.Update.Session").CreateUpdateSearcher();
        searcher.Online = false;
        var found = searcher.Search("IsInstalled=0 and IsHidden=0").Updates;
        var (drivers, others) = (new List<string>(), new List<string>());
        for (var i = 0; i < found.Count; i++)
        {
            const int driver = 2;
            var update = found.Item(i);
            ((int)update.Type == driver ? drivers : others).Add((string)update.Title);
        }
        if (drivers.Count + others.Count > 0)
            return new(CheckLevel.Look, title, $"{Count(drivers.Count + others.Count, "update is", "updates are")} waiting and may install while you play: {List([.. drivers, .. others])}.", button, link);
        return new(CheckLevel.Good, title, "Windows knows of no waiting system or driver update.", button, link);
    }

    static Check StoreUpdates()
    {
        const string title = "Store app updates", button = "Open Store", link = "ms-windows-store://downloadsandupdates";
        var (active, waiting, failed) = (new List<string>(), new List<string>(), new List<string>());
        foreach (var item in new AppInstallManager().AppInstallItems)
        {
            var state = item.GetCurrentStatus().InstallState;
            var list = state switch
            {
                AppInstallState.Completed or AppInstallState.Canceled => null,
                AppInstallState.Error => failed,
                AppInstallState.Paused or AppInstallState.PausedLowBattery or AppInstallState.PausedWiFiRecommended
                    or AppInstallState.PausedWiFiRequired or AppInstallState.ReadyToDownload => waiting,
                _ => active,
            };
            list?.Add(item.PackageFamilyName.Split('_')[0]);
        }
        if (active.Count > 0) return new(CheckLevel.Fix, title, $"The Store is updating {List(active)} now. Wait or pause it before you play.", button, link);
        if (failed.Count > 0) return new(CheckLevel.Look, title, $"An update failed and the Store may try it again: {List(failed)}.", button, link);
        if (waiting.Count > 0) return new(CheckLevel.Look, title, $"{Count(waiting.Count, "app update is", "app updates are")} waiting: {List(waiting)}.", button, link);
        return new(CheckLevel.Good, title, "The Store is not updating any app.");
    }

    static Check Shutdowns()
    {
        const string title = "Sudden shutdowns";
        var events = Events("Microsoft-Windows-Kernel-Power", "EventID=41");
        if (events.Count == 0) return new(CheckLevel.Good, title, $"The PC did not lose power or freeze in the last {EventDays} days.");
        // The first value is the blue screen code. 0 means that the PC stopped without one.
        var blueScreens = events.Count(e => e.FirstValue is not (null or "0"));
        var cause = blueScreens == events.Count ? "Windows recorded a blue screen each time."
            : blueScreens > 0 ? $"Windows recorded a blue screen {Times(blueScreens)}."
            : "There was no blue screen, so it was a power cut, a freeze, a held power button or a power supply problem.";
        return new(CheckLevel.Look, title, $"The PC stopped without shutting down {Times(events.Count)} in {EventDays} days, last on {Date(events[0].Time)}. {cause}");
    }

    static Check HardwareErrors()
    {
        const string title = "Hardware errors";
        var events = Events("Microsoft-Windows-WHEA-Logger", "(Level=1 or Level=2 or Level=3)");
        return events.Count > 0
            ? new(CheckLevel.Look, title, $"Windows recorded {Count(events.Count, "hardware error", "hardware errors")} in {EventDays} days, last on {Date(events[0].Time)}. Overclocking, undervolting or a faulty part can cause this.", "Event Viewer", "eventvwr.msc")
            : new(CheckLevel.Good, title, $"Windows recorded no hardware error in the last {EventDays} days.");
    }

    static Check GraphicsCrashes()
    {
        const string title = "Graphics driver crashes";
        var events = Events("Display", "EventID=4101");
        return events.Count > 0
            ? new(CheckLevel.Look, title, $"The graphics driver stopped and restarted {Times(events.Count)} in {EventDays} days, last on {Date(events[0].Time)}.", "Event Viewer", "eventvwr.msc")
            : new(CheckLevel.Good, title, $"Windows recorded no graphics driver restart in the last {EventDays} days.");
    }

    static Check RefreshRate()
    {
        const string title = "Screen refresh rate";
        const uint attached = 1;
        var (slow, fine) = (new List<string>(), new List<string>());
        var device = new DisplayDevice { Size = Marshal.SizeOf<DisplayDevice>() };
        for (uint i = 0; EnumDisplayDevices(null, i, ref device, 0); i++)
        {
            if ((device.Flags & attached) == 0) continue;
            var now = new DisplayMode { Size = (ushort)Marshal.SizeOf<DisplayMode>() };
            if (!EnumDisplaySettings(device.Name, -1, ref now)) continue;
            var best = now.Hertz;
            var mode = new DisplayMode { Size = now.Size };
            for (var m = 0; EnumDisplaySettings(device.Name, m, ref mode); m++)
                if (mode.Width == now.Width && mode.Height == now.Height) best = Math.Max(best, mode.Hertz);
            // 59 and 60 Hz are the same rate with different rounding.
            if (best > now.Hertz + 1) slow.Add($"{now.Hertz} Hz but can do {best} Hz"); else fine.Add($"{now.Hertz} Hz");
        }
        if (slow.Count > 0) return new(CheckLevel.Fix, title, $"A screen runs at {string.Join(", another at ", slow)}. Choose the higher rate.", "Display settings", "ms-settings:display-advanced");
        if (fine.Count == 0) throw new InvalidOperationException("No screen was found.");
        return new(CheckLevel.Good, title, fine.Count == 1 ? $"The screen runs at its highest rate, {fine[0]}." : $"Every screen runs at its highest rate: {string.Join(", ", fine)}.");
    }

    static Check Memory()
    {
        const string title = "Memory";
        var sticks = Wmi("SELECT Capacity, Speed, ConfiguredClockSpeed FROM Win32_PhysicalMemory")
            .Select(m => (Size: Convert.ToInt64(m["Capacity"] ?? 0), Rated: Convert.ToInt32(m["Speed"] ?? 0), Now: Convert.ToInt32(m["ConfiguredClockSpeed"] ?? 0))).ToList();
        if (sticks.Count == 0) throw new InvalidOperationException("Windows did not list the memory.");
        var (size, now, rated) = (sticks.Sum(s => s.Size) / 1073741824, sticks.Min(s => s.Now), sticks.Min(s => s.Rated));
        if (now > 0 && now < rated)
            return new(CheckLevel.Look, title, $"The memory runs at {now} MT/s but is rated for {rated} MT/s. Turn on XMP or EXPO in the BIOS.");
        if (sticks.Count == 1)
            return new(CheckLevel.Look, title, $"The PC has one {size} GB memory module. Two matching modules usually give more FPS.");
        return new(CheckLevel.Good, title, $"{size} GB in {sticks.Count} modules{(now > 0 ? $", running at {now} MT/s" : "")}.");
    }

    static Check DriveSpace()
    {
        const string title = "Drive space";
        var drive = new DriveInfo(Path.GetPathRoot(Environment.SystemDirectory)!);
        var (free, share) = (drive.AvailableFreeSpace / 1073741824.0, 100.0 * drive.AvailableFreeSpace / drive.TotalSize);
        return free < 15 || share < 10
            ? new(CheckLevel.Look, title, $"The Windows drive has only {free:0} GB free. A nearly full drive can cause stutter.", "Storage settings", "ms-settings:storagesense")
            : new(CheckLevel.Good, title, $"The Windows drive has {free:0} GB free.");
    }

    static Check Recording()
    {
        const string title = "Background recording";
        using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\GameDVR");
        return key?.GetValue("HistoricalCaptureEnabled") is 1
            ? new(CheckLevel.Look, title, "Windows records your last minutes of play all the time, which can lower FPS.", "Capture settings", "ms-settings:gaming-gamedvr")
            : new(CheckLevel.Good, title, "Windows does not record games in the background.");
    }

    static Check Network()
    {
        const string title = "Network";
        var used = NetworkInterface.GetAllNetworkInterfaces()
            .Where(n => n.OperationalStatus == OperationalStatus.Up && n.GetIPProperties().GatewayAddresses.Count > 0)
            .OrderBy(n => n.NetworkInterfaceType == NetworkInterfaceType.Wireless80211).ToList();
        var card = used.FirstOrDefault(n => n.NetworkInterfaceType is NetworkInterfaceType.Ethernet or NetworkInterfaceType.GigabitEthernet or NetworkInterfaceType.Wireless80211);
        if (card is null) return new(CheckLevel.Look, title, "No cable or Wi-Fi connection was found.", "Network settings", "ms-settings:network");
        var speed = card.Speed / 1_000_000;
        if (card.NetworkInterfaceType == NetworkInterfaceType.Wireless80211)
            return new(CheckLevel.Look, title, "The PC uses Wi-Fi. A cable usually gives a steadier ping.", "Network settings", "ms-settings:network");
        return speed is > 0 and < 1000
            ? new(CheckLevel.Look, title, $"The network cable runs at {speed} Mbps. A damaged or old cable can cause this.", "Network settings", "ms-settings:network")
            : new(CheckLevel.Good, title, $"The PC uses a network cable at {speed} Mbps.");
    }

    // Helpers

    static List<ManagementBaseObject> Wmi(string query)
    {
        using var searcher = new ManagementObjectSearcher(query);
        using var results = searcher.Get();
        return results.Cast<ManagementBaseObject>().ToList();
    }

    static dynamic Com(string name) => Activator.CreateInstance(Type.GetTypeFromProgID(name, throwOnError: true)!)!;

    /// <summary>Events from the System log of the last 30 days, newest first.</summary>
    static List<(DateTime Time, string? FirstValue)> Events(string provider, string condition)
    {
        var query = new EventLogQuery("System", PathType.LogName,
            $"*[System[Provider[@Name='{provider}'] and {condition} and TimeCreated[timediff(@SystemTime) <= {EventDays * 86_400_000L}]]]") { ReverseDirection = true };
        var result = new List<(DateTime, string?)>();
        using var reader = new EventLogReader(query);
        while (reader.ReadEvent() is { } entry)
            using (entry) result.Add((entry.TimeCreated ?? default, entry.Properties.Count > 0 ? $"{entry.Properties[0].Value}" : null));
        return result;
    }

    static string Count(int n, string one, string many) => $"{n} {(n == 1 ? one : many)}";
    static string Times(int n) => n == 1 ? "once" : $"{n} times";
    static string Date(DateTime d) => d.ToString("d MMMM", CultureInfo.InvariantCulture);
    static string List(List<string> names) => string.Join(", ", names.Take(3)) + (names.Count > 3 ? $" and {names.Count - 3} more" : "");

    [StructLayout(LayoutKind.Sequential)]
    struct PowerStatus { public byte Line, Flag, Percent, Saver; public int Life, FullLife; }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct DisplayDevice
    {
        public int Size;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string Name;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Text;
        public uint Flags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Id;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Key;
    }

    [StructLayout(LayoutKind.Explicit, Size = 220)]
    struct DisplayMode // DEVMODEW
    {
        [FieldOffset(68)] public ushort Size;
        [FieldOffset(172)] public uint Width;
        [FieldOffset(176)] public uint Height;
        [FieldOffset(184)] public uint Hertz;
    }

    [DllImport("kernel32.dll")]
    static extern bool GetSystemPowerStatus(out PowerStatus status);
    [DllImport("kernel32.dll")]
    static extern nint LocalFree(nint memory);
    [DllImport("powrprof.dll")]
    static extern uint PowerGetActiveScheme(nint root, out nint scheme);
    [DllImport("powrprof.dll")]
    static extern uint PowerGetEffectiveOverlayScheme(out Guid scheme);
    [DllImport("powrprof.dll")]
    static extern uint PowerReadACValueIndex(nint root, in Guid scheme, in Guid group, in Guid setting, out uint value);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    static extern bool EnumDisplayDevices(string? device, uint index, ref DisplayDevice result, uint flags);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    static extern bool EnumDisplaySettings(string device, int mode, ref DisplayMode result);
}
