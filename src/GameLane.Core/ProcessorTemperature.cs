using System.Runtime.InteropServices;
using System.Runtime.Intrinsics.X86;
using System.Security.AccessControl;
using System.Security.Principal;
using Microsoft.Win32;

namespace GameLane;

/// <summary>
/// Reads the temperature of an AMD Ryzen or Intel Core processor through PawnIO, a signed driver that the GameLane setup or another program installs.
/// This program never installs or starts the driver. It loads PawnIO's signed module for the processor and calls its read function only.
/// Needs admin rights.
/// </summary>
internal sealed class ProcessorTemperature : IDisposable
{
    // The register that Linux (k10temp) and LibreHardwareMonitor read for the processor temperature.
    const ulong AmdTemperature = 0x59800;
    // IA32_PACKAGE_THERM_STATUS and MSR_TEMPERATURE_TARGET in Intel's manual, volume 4
    const ulong IntelTemperature = 0x1B1, IntelLimit = 0x1A2;

    static readonly string Library = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "PawnIO", "PawnIOLib.dll");
    static readonly string Module = Path.Combine(AppContext.BaseDirectory, "PawnIO", IsRyzen() ? "AMDFamily17.bin" : "IntelMSR.bin");

    readonly nint _library, _handle;
    readonly Execute? _execute;
    readonly Close? _close;
    readonly Mutex? _bus;
    readonly double _offset = Offset();
    readonly bool _ready;

    /// <summary>Why there is no reading, or null when there is one.</summary>
    public string? Problem { get; private set; }

    /// <summary>True for AMD Ryzen and for Intel processors with a sensor for the whole chip.</summary>
    public static bool Supported { get; } = IsRyzen() || IsIntel();

    public static bool Installed => File.Exists(Library);

    public ProcessorTemperature()
    {
        try
        {
            _library = NativeLibrary.Load(Library);
            _execute = Function<Execute>("pawnio_execute");
            _close = Function<Close>("pawnio_close");
            var module = File.ReadAllBytes(Module);
            if (Failed("open", Function<Open>("pawnio_open")(out _handle))) return;
            if (Failed("load", Function<Load>("pawnio_load")(_handle, module, (nuint)module.Length))) return;
            if (!IsRyzen()) { _ready = true; return; }
            // Monitoring programs share this lock, so that two of them never use the register at the same time.
            var everyone = new MutexSecurity();
            everyone.AddAccessRule(new MutexAccessRule(new SecurityIdentifier(WellKnownSidType.WorldSid, null), MutexRights.FullControl, AccessControlType.Allow));
            _bus = MutexAcl.Create(false, @"Global\Access_PCI", out _, everyone);
            _ready = true;
        }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException or IOException or UnauthorizedAccessException or WaitHandleCannotBeOpenedException)
        {
            Problem = e.Message;
        }
    }

    public double? Read()
    {
        if (!_ready) return null;
        if (_bus is null) return Usable(ReadRegister("ioctl_read_msr", IntelTemperature) is { } status && ReadRegister("ioctl_read_msr", IntelLimit) is { } limit ? DecodeIntel(status, limit) : null);
        try
        {
            if (!_bus.WaitOne(100)) { Problem = "Another program is using the sensor."; return null; }
        }
        catch (AbandonedMutexException) { } // its owner crashed, and the lock is ours now
        try
        {
            return Usable(ReadRegister("ioctl_read_smn", AmdTemperature) is { } raw ? Decode((uint)raw) + _offset : null);
        }
        finally { _bus.ReleaseMutex(); }
    }

    ulong? ReadRegister(string function, ulong register)
    {
        var value = new ulong[1];
        Problem = null;
        if (Failed("read", _execute!(_handle, function, [register], 1, value, 1, out var count))) return null;
        return count == 1 ? value[0] : null;
    }

    double? Usable(double? celsius)
    {
        if (celsius is > 0 and <= 125) return celsius;
        Problem ??= "The sensor gave no usable value.";
        return null;
    }

    /// <summary>Intel reports how many degrees are left until the limit. Null when the processor does not state its limit.</summary>
    internal static double? DecodeIntel(ulong status, ulong limit) =>
        ((limit >> 16) & 0xFF) is > 0 and var highest ? (double)highest - ((status >> 16) & 0x7F) : null;

    /// <summary>Bits 21 to 31 hold steps of 0.125 °C. Bit 19, or bits 16 and 17 together, mean that the scale starts at -49 °C.</summary>
    internal static double Decode(uint raw) => (raw >> 21) * 0.125 - ((raw & 0x80000) != 0 || (raw & 0x30000) == 0x30000 ? 49 : 0);

    // Some early models report a higher number than the real temperature. The table is from Linux (k10temp).
    static double Offset()
    {
        var name = Registry.GetValue(@"HKEY_LOCAL_MACHINE\HARDWARE\DESCRIPTION\System\CentralProcessor\0", "ProcessorNameString", null) as string ?? "";
        if (name.Contains("1600X") || name.Contains("1700X") || name.Contains("1800X")) return -20;
        if (name.Contains("Threadripper 19") || name.Contains("Threadripper 29")) return -27;
        return name.Contains("2700X") ? -10 : 0;
    }

    static bool IsRyzen()
    {
        if (!X86Base.IsSupported || X86Base.CpuId(0, 0).Ebx != 0x68747541) return false; // "Auth" of AuthenticAMD
        var id = X86Base.CpuId(1, 0).Eax;
        return ((id >> 8) & 15) + ((id >> 20) & 255) is >= 0x17 and <= 0x1A;
    }

    static bool IsIntel() => X86Base.IsSupported && X86Base.CpuId(0, 0) is { Ebx: 0x756E6547, Eax: >= 6 } // "Genu" of GenuineIntel
        && (X86Base.CpuId(6, 0).Eax & 0x40) != 0; // has the sensor for the whole chip

    bool Failed(string step, int result)
    {
        if (result >= 0) return false;
        Problem = result == unchecked((int)0x80070005) ? "PawnIO needs admin rights." : $"PawnIO failed to {step} (0x{result:X8}).";
        return true;
    }

    T Function<T>(string name) where T : Delegate => Marshal.GetDelegateForFunctionPointer<T>(NativeLibrary.GetExport(_library, name));

    public void Dispose()
    {
        if (_handle != 0) _ = _close!(_handle);
        _bus?.Dispose();
        if (_library != 0) NativeLibrary.Free(_library);
    }

    delegate int Open(out nint handle);
    delegate int Load(nint handle, byte[] module, nuint size);
    delegate int Execute(nint handle, [MarshalAs(UnmanagedType.LPStr)] string name, ulong[] input, nuint inputCount, [In, Out] ulong[] output, nuint outputCount, out nuint returned);
    delegate int Close(nint handle);
}
