using System.Runtime.InteropServices;

namespace GameLane;

/// <summary>
/// Reads the power and temperature of the main graphics card. The library of an NVIDIA or AMD driver gives both.
/// Windows itself gives the temperature for other cards, and when that library is missing or refuses.
/// Only reads. Nothing on the card is changed.
/// </summary>
internal sealed class GpuSensors : IDisposable
{
    readonly GraphicsCard? _card = GraphicsCard.FindMain();
    readonly NvidiaSensors? _nvidia;
    readonly AmdSensors? _amd;

    public GpuSensors()
    {
        // When Windows does not name the vendor, both libraries are tried.
        if (_card is not { Vendor: not 0 and not GraphicsCard.Nvidia }) _nvidia = NvidiaSensors.Open(_card);
        if (_nvidia is null && _card is not { Vendor: not 0 and not GraphicsCard.Amd }) _amd = AmdSensors.Open(_card);
    }

    public string? CounterName => _card?.CounterName;

    /// <summary>For the test program.</summary>
    public string Source => $"vendor {_card?.Vendor:X4}, {_card?.Memory >> 20} MB, bus {_card?.Bus}, "
        + (_nvidia is not null ? "NVIDIA library" : _amd is not null ? "AMD library" : "Windows only") + $", Windows says {_card?.Celsius():0.0} °C";

    public (double? Watts, double? Celsius) Read()
    {
        var (watts, celsius) = _nvidia?.Read() ?? _amd?.Read() ?? default;
        return (watts, celsius ?? _card?.Celsius());
    }

    public void Dispose()
    {
        _nvidia?.Dispose();
        _amd?.Dispose();
        _card?.Dispose();
    }
}

/// <summary>NVML, which every NVIDIA driver installs.</summary>
internal sealed class NvidiaSensors : IDisposable
{
    readonly nint _library;
    readonly GetValue? _power;
    readonly GetTemperature? _temperature;
    nint _device;

    NvidiaSensors(nint library)
    {
        _library = library;
        _power = Function<GetValue>("nvmlDeviceGetPowerUsage");
        _temperature = Function<GetTemperature>("nvmlDeviceGetTemperature");
    }

    /// <summary>Null when there is no working NVIDIA driver.</summary>
    public static NvidiaSensors? Open(GraphicsCard? card)
    {
        // Current drivers put the library in System32. Older standard drivers use the NVSMI folder.
        string[] places =
        [
            Path.Combine(Environment.SystemDirectory, "nvml.dll"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "NVIDIA Corporation", "NVSMI", "nvml.dll"),
        ];
        foreach (var place in places)
        {
            if (!File.Exists(place) || !NativeLibrary.TryLoad(place, out var library)) continue;
            var sensors = new NvidiaSensors(library);
            if (sensors.Function<Simple>("nvmlInit_v2") is { } start && start() == 0)
            {
                if (sensors.FindDevice(card)) return sensors;
                sensors.Dispose();
            }
            else NativeLibrary.Free(library);
        }
        return null;
    }

    bool FindDevice(GraphicsCard? card)
    {
        if (card is { Bus: >= 0 } && Function<GetByAddress>("nvmlDeviceGetHandleByPciBusId_v2") is { } byAddress
            && byAddress($"00000000:{card.Bus:X2}:{card.Device:X2}.{card.Function}", out _device) == 0) return true;
        return Function<GetByIndex>("nvmlDeviceGetHandleByIndex_v2") is { } byIndex && byIndex(0, out _device) == 0;
    }

    /// <summary>Each value can be missing on its own. Many laptop cards do not report power.</summary>
    public (double? Watts, double? Celsius) Read() => (
        _power is not null && _power(_device, out var milliwatts) == 0 ? milliwatts / 1000.0 : null,
        _temperature is not null && _temperature(_device, 0, out var celsius) == 0 ? celsius : null);

    T? Function<T>(string name) where T : Delegate =>
        NativeLibrary.TryGetExport(_library, name, out var address) ? Marshal.GetDelegateForFunctionPointer<T>(address) : null;

    public void Dispose()
    {
        _ = Function<Simple>("nvmlShutdown")?.Invoke();
        NativeLibrary.Free(_library);
    }

    delegate int Simple();
    delegate int GetByIndex(uint index, out nint device);
    delegate int GetByAddress([MarshalAs(UnmanagedType.LPStr)] string address, out nint device);
    delegate int GetValue(nint device, out uint value);
    delegate int GetTemperature(nint device, int sensor, out uint celsius);
}

/// <summary>ADL, which every AMD driver installs.</summary>
internal sealed class AmdSensors : IDisposable
{
    // Sensor numbers from ADL_PMLOG_SENSORS in AMD's display-library, adl_defines.h
    const int TemperatureEdge = 8, AsicPower = 23, BoardPower = 73, SensorCount = 256;
    // Size and position of the bus number in AdapterInfo, adl_structures.h
    const int InfoSize = 1572, InfoIndex = 4, InfoBus = 264;

    readonly nint _context;
    int _adapter = -1;

    AmdSensors(nint context) => _context = context;

    /// <summary>Null when there is no working AMD driver, or when it does not support these sensors.</summary>
    public static AmdSensors? Open(GraphicsCard? card)
    {
        try
        {
            if (ADL2_Main_Control_Create(Allocate, 1, out var context) != 0) return null;
            var sensors = new AmdSensors(context);
            if (sensors.FindAdapter(card)) return sensors;
            sensors.Dispose();
        }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException) { }
        return null;
    }

    bool FindAdapter(GraphicsCard? card)
    {
        if (ADL2_Adapter_NumberOfAdapters_Get(_context, out var count) != 0 || count <= 0) return false;
        var info = new byte[count * InfoSize];
        if (card is { Bus: >= 0 } && ADL2_Adapter_AdapterInfo_Get(_context, info, info.Length) == 0)
            for (var i = 0; i < count; i++)
                if (BitConverter.ToInt32(info, i * InfoSize + InfoBus) == card.Bus && Sensors(_adapter = BitConverter.ToInt32(info, i * InfoSize + InfoIndex)) is not null)
                    return true;
        // The graphics chip inside an AMD processor has no edge sensor, so this finds a card.
        _adapter = Enumerable.Range(0, count).FirstOrDefault(i => Sensors(i) is { } s && s(TemperatureEdge) is not null, -1);
        return _adapter >= 0;
    }

    public (double? Watts, double? Celsius) Read() =>
        Sensors(_adapter) is { } sensor ? (sensor(BoardPower) ?? sensor(AsicPower), sensor(TemperatureEdge)) : default;

    Func<int, int?>? Sensors(int adapter)
    {
        // ADLPMLogDataOutput: a size, then 256 pairs of "supported" and "value". The spare room is for newer drivers.
        var data = new int[1 + SensorCount * 2 + 64];
        return ADL2_New_QueryPMLogData_Get(_context, adapter, data) == 0
            ? sensor => data[1 + sensor * 2] != 0 ? data[2 + sensor * 2] : null
            : null;
    }

    public void Dispose() => _ = ADL2_Main_Control_Destroy(_context);

    delegate nint AllocateCallback(int size);
    // Kept in a field, because AMD's library calls it later.
    static readonly AllocateCallback Allocate = Marshal.AllocHGlobal;

    [DllImport("atiadlxx.dll"), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    static extern int ADL2_Main_Control_Create(AllocateCallback allocate, int connectedOnly, out nint context);
    [DllImport("atiadlxx.dll"), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    static extern int ADL2_Main_Control_Destroy(nint context);
    [DllImport("atiadlxx.dll"), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    static extern int ADL2_Adapter_NumberOfAdapters_Get(nint context, out int count);
    [DllImport("atiadlxx.dll"), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    static extern int ADL2_Adapter_AdapterInfo_Get(nint context, [In, Out] byte[] info, int size);
    [DllImport("atiadlxx.dll"), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    static extern int ADL2_New_QueryPMLogData_Get(nint context, int adapter, [In, Out] int[] data);
}
