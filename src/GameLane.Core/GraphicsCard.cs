using System.Runtime.InteropServices;

namespace GameLane;

/// <summary>
/// The graphics card that a game most likely uses, found through Windows, so it works with every vendor and driver.
/// A laptop often has a second, weaker chip inside the processor.
/// </summary>
internal sealed class GraphicsCard : IDisposable
{
    public const uint Nvidia = 0x10DE, Amd = 0x1002;

    // Numbers from KMTQUERYADAPTERINFOTYPE in d3dkmthk.h
    const int SegmentSize = 3, Address = 6, AdapterType = 15, DeviceIds = 31, PerformanceData = 62;

    readonly uint _handle;

    public uint Vendor { get; }
    public ulong Memory { get; }
    public int Bus { get; }
    public int Device { get; }
    public int Function { get; }

    /// <summary>How Windows names this card in its "GPU Engine" counters.</summary>
    public string CounterName { get; }

    GraphicsCard(Adapter adapter)
    {
        _handle = adapter.Handle;
        CounterName = $"luid_0x{adapter.LuidHigh:X8}_0x{adapter.LuidLow:X8}_";
        Vendor = Query(_handle, DeviceIds, 28) is { } ids ? BitConverter.ToUInt32(ids, 4) : 0;
        Memory = Query(_handle, SegmentSize, 24) is { } sizes ? BitConverter.ToUInt64(sizes, 0) : 0;
        var address = Query(_handle, Address, 12);
        (Bus, Device, Function) = address is null ? (-1, -1, -1)
            : (BitConverter.ToInt32(address, 0), BitConverter.ToInt32(address, 4), BitConverter.ToInt32(address, 8));
    }

    /// <summary>Null when Windows lists no real graphics card.</summary>
    public static GraphicsCard? FindMain()
    {
        var list = new AdapterList();
        if (D3DKMTEnumAdapters2(ref list) != 0 || list.Count == 0) return null;
        var buffer = Marshal.AllocHGlobal((int)list.Count * Marshal.SizeOf<Adapter>());
        try
        {
            list.Adapters = buffer;
            if (D3DKMTEnumAdapters2(ref list) != 0) return null;
            var found = new List<(GraphicsCard Card, bool Discrete)>();
            for (var i = 0; i < list.Count; i++)
            {
                var adapter = Marshal.PtrToStructure<Adapter>(buffer + i * Marshal.SizeOf<Adapter>());
                var type = Query(adapter.Handle, AdapterType, 4) is { } bits ? BitConverter.ToUInt32(bits) : 0;
                // Bit 0: can draw. Bit 2: software only. Bit 4: the strong card of a laptop with two. Bit 6: a virtual screen.
                if ((type & 0b1000101) == 1) found.Add((new GraphicsCard(adapter), (type & 16) != 0));
                else Close(adapter.Handle);
            }
            var sorted = found.OrderByDescending(f => f.Discrete).ThenByDescending(f => f.Card.Memory).Select(f => f.Card).ToList();
            foreach (var other in sorted.Skip(1)) other.Dispose();
            return sorted.FirstOrDefault();
        }
        finally { Marshal.FreeHGlobal(buffer); }
    }

    /// <summary>The temperature that Task Manager shows. Null when the driver does not report it to Windows.</summary>
    public double? Celsius() =>
        Query(_handle, PerformanceData, 64) is { } data && BitConverter.ToUInt32(data, 56) is > 0 and < 1500 and var tenths ? tenths / 10.0 : null;

    static byte[]? Query(uint adapter, int type, int size)
    {
        var data = new byte[size];
        var pin = GCHandle.Alloc(data, GCHandleType.Pinned);
        try
        {
            var query = new AdapterQuery { Adapter = adapter, Type = type, Data = pin.AddrOfPinnedObject(), Size = (uint)size };
            return D3DKMTQueryAdapterInfo(ref query) == 0 ? data : null;
        }
        finally { pin.Free(); }
    }

    static void Close(uint handle) => _ = D3DKMTCloseAdapter(ref handle);

    public void Dispose() => Close(_handle);

    [StructLayout(LayoutKind.Sequential)]
    struct Adapter { public uint Handle, LuidLow; public int LuidHigh; public uint Sources; public int MoveRegions; }
    [StructLayout(LayoutKind.Sequential)]
    struct AdapterList { public uint Count; public nint Adapters; }
    [StructLayout(LayoutKind.Sequential)]
    struct AdapterQuery { public uint Adapter; public int Type; public nint Data; public uint Size; }

    [DllImport("gdi32.dll")]
    static extern int D3DKMTEnumAdapters2(ref AdapterList list);
    [DllImport("gdi32.dll")]
    static extern int D3DKMTQueryAdapterInfo(ref AdapterQuery query);
    [DllImport("gdi32.dll")]
    static extern int D3DKMTCloseAdapter(ref uint handle);
}
