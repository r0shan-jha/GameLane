using System.Runtime.InteropServices;

namespace GameLane;

/// <summary>One background program. Processor and Graphics are shares of the whole PC in percent, Disk is in MB per second.</summary>
internal sealed record BusyTask(string Name, string? Kind, double Processor, double Graphics, double Disk);

/// <summary>A null value means that this PC does not share the reading.</summary>
internal sealed record Reading(double? ProcessorWatts, double? ProcessorCelsius, string? TemperatureProblem, double? GraphicsWatts, double? GraphicsCelsius, double? ProcessorLoad,
    double? GraphicsLoad, double? SpeedLimit, double MemoryPercent, double MemoryGigabytes, Battery? Battery, IReadOnlyList<BusyTask> Busy);

/// <summary>
/// Measures power, load and busy background programs. Each reading covers the time since the one before it.
/// It opens no game process: Windows returns the numbers of every process in one list.
/// </summary>
internal sealed class LiveReadings : IDisposable
{
    // Below these a program does not matter for a game.
    const double MinProcessor = 1, MinGraphics = 2, MinDisk = 5;

    readonly Pdh _pdh = new();
    GpuSensors _gpu = new();
    bool _gpuWorked;
    readonly nint _energy, _engines, _limit;
    Dictionary<int, Usage> _last = [];
    long _lastTime;

    public LiveReadings()
    {
        _energy = _pdh.Add(@"\Energy Meter(*)\Power");
        _engines = _pdh.Add(@"\GPU Engine(*)\Utilization Percentage");
        _limit = _pdh.Add(@"\Processor Information(_Total)\% Performance Limit");
        _pdh.Collect();
        _last = ReadProcesses();
        _lastTime = Environment.TickCount64;
    }

    /// <summary>Which card and library the graphics readings come from.</summary>
    public string GraphicsSource => _gpu.Source;

    ProcessorTemperature? _temperature;

    /// <param name="leaveOut">File names, such as the game's programs, that are not background tasks.</param>
    /// <param name="processorTemperature">Whether to read the processor temperature through PawnIO.</param>
    public Reading Read(IReadOnlySet<string> leaveOut, bool processorTemperature)
    {
        if (processorTemperature) _temperature ??= new ProcessorTemperature();
        else { _temperature?.Dispose(); _temperature = null; }
        _pdh.Collect();
        var now = ReadProcesses();
        var time = Environment.TickCount64;
        var seconds = Math.Max(0.1, (time - _lastTime) / 1000.0);

        // The busiest engine of a graphics card is its load, which is how Task Manager shows it.
        var engines = _pdh.Read(_engines);
        var main = _gpu.CounterName is { } card ? engines.Where(e => e.Instance.Contains(card, StringComparison.OrdinalIgnoreCase)).ToList() : [];
        if (main.Count == 0) main = engines;
        var graphicsLoad = main.Count == 0 ? (double?)null
            : Math.Min(100, main.GroupBy(e => e.Instance[(e.Instance.IndexOf("luid", StringComparison.Ordinal) is var i and >= 0 ? i : 0)..]).Max(g => g.Sum(e => e.Value)));
        var graphicsByProcess = new Dictionary<int, double>();
        foreach (var (instance, value) in engines)
            if (instance.Split('_') is ["pid", var text, ..] && int.TryParse(text, out var id))
                graphicsByProcess[id] = Math.Max(graphicsByProcess.GetValueOrDefault(id), value);

        var budget = seconds * 1e7 * Environment.ProcessorCount; // 100 ns units over all cores
        var used = now.Select(p => _last.TryGetValue(p.Key, out var old) && old.Started == p.Value.Started
            ? (Id: p.Key, p.Value.Name, Processor: 100 * (p.Value.Processor - old.Processor) / budget, Disk: (p.Value.Bytes - old.Bytes) / 1e6 / seconds)
            : (Id: p.Key, p.Value.Name, Processor: 100 * p.Value.Processor / budget, Disk: 0.0)).ToList();
        // A process that started just now can hold more time than the interval. The total stays below 100.
        double? processorLoad = _last.TryGetValue(0, out var idleBefore) && now.TryGetValue(0, out var idleNow)
            ? Math.Clamp(100 - 100 * (idleNow.Processor - idleBefore.Processor) / budget, 0, 100) : null;

        var busy = new List<BusyTask>();
        foreach (var group in used.Where(p => p.Id != 0 && p.Id != Environment.ProcessId && !Ignored.Contains(p.Name) && !leaveOut.Contains(p.Name))
                     .GroupBy(p => p.Name, StringComparer.OrdinalIgnoreCase))
        {
            var (cpu, disk, gpu) = (Math.Min(100, group.Sum(p => p.Processor)), group.Sum(p => p.Disk), group.Sum(p => graphicsByProcess.GetValueOrDefault(p.Id)));
            if (cpu < MinProcessor && gpu < MinGraphics && disk < MinDisk) continue;
            busy.Add(new BusyTask(NameOf(group.Key, group.First().Id), KnownPrograms.Kind(group.Key), cpu, Math.Min(100, gpu), disk));
        }
        busy.Sort((a, b) => Weight(b).CompareTo(Weight(a)));
        _last = now;
        _lastTime = time;

        var (watts, celsius) = _gpu.Read();
        if (watts is not null || celsius is not null) _gpuWorked = true;
        else if (_gpuWorked)
        {
            // The driver was updated or restarted, so its library has to be opened again.
            _gpu.Dispose();
            _gpu = new GpuSensors();
            _gpuWorked = false;
        }
        var packages = _pdh.Read(_energy).Where(e => e.Instance.EndsWith("_PKG", StringComparison.OrdinalIgnoreCase)).ToList();
        var memory = new MemoryStatus { Length = (uint)Marshal.SizeOf<MemoryStatus>() };
        _ = GlobalMemoryStatusEx(ref memory);
        return new Reading(packages.Count > 0 ? packages.Sum(p => p.Value) / 1000 : null, _temperature?.Read(), _temperature?.Problem, watts, celsius, processorLoad, graphicsLoad,
            _pdh.Read(_limit) is [var limit, ..] ? limit.Value : null,
            memory.Load, memory.Total / 1073741824.0, Battery.Read(), busy);
    }

    static double Weight(BusyTask t) => t.Processor + t.Graphics + t.Disk / 10;

    // Windows needs dwm and csrss to draw the screen, and "Memory Compression" is memory, not work.
    static readonly HashSet<string> Ignored = new(StringComparer.OrdinalIgnoreCase) { "dwm.exe", "csrss.exe", "Memory Compression", "Registry", "Secure System" };

    readonly Dictionary<string, string> _names = new(StringComparer.OrdinalIgnoreCase);

    string NameOf(string file, int id)
    {
        if (_names.TryGetValue(file, out var name)) return name;
        return _names[file] = Programs.PathOf(id) is { } path ? Programs.DisplayName(path) : Path.GetFileNameWithoutExtension(file);
    }

    public void Dispose()
    {
        _pdh.Dispose();
        _gpu.Dispose();
        _temperature?.Dispose();
    }

    readonly record struct Usage(string Name, long Started, long Processor, long Bytes);

    static Dictionary<int, Usage> ReadProcesses()
    {
        const int systemProcessInformation = 5, tooSmall = unchecked((int)0xC0000004);
        var size = 1 << 20;
        while (true)
        {
            var buffer = Marshal.AllocHGlobal(size);
            try
            {
                var status = NtQuerySystemInformation(systemProcessInformation, buffer, size, out var needed);
                if (status == tooSmall) { size = needed + (1 << 18); continue; }
                var result = new Dictionary<int, Usage>();
                if (status != 0) return result;
                // Offsets in the 64-bit SYSTEM_PROCESS_INFORMATION
                for (var p = buffer; ; p += Marshal.ReadInt32(p))
                {
                    var length = Marshal.ReadInt16(p, 56) / 2;
                    var name = length > 0 ? Marshal.PtrToStringUni(Marshal.ReadIntPtr(p, 64), length) : "";
                    result[(int)Marshal.ReadInt64(p, 80)] = new Usage(name, Marshal.ReadInt64(p, 32),
                        Marshal.ReadInt64(p, 40) + Marshal.ReadInt64(p, 48), Marshal.ReadInt64(p, 232) + Marshal.ReadInt64(p, 240));
                    if (Marshal.ReadInt32(p) == 0) return result;
                }
            }
            finally { Marshal.FreeHGlobal(buffer); }
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    struct MemoryStatus { public uint Length, Load; public ulong Total, Free, TotalPage, FreePage, TotalVirtual, FreeVirtual, Extended; }

    [DllImport("ntdll.dll")]
    static extern int NtQuerySystemInformation(int kind, nint buffer, int size, out int needed);
    [DllImport("kernel32.dll")]
    static extern bool GlobalMemoryStatusEx(ref MemoryStatus status);
}
