using System.Runtime.InteropServices;

namespace GameLane;

/// <summary>Reads Windows performance counters by their English names, so it works in every Windows language.</summary>
internal sealed class Pdh : IDisposable
{
    const uint FormatDouble = 0x200, NoCap = 0x8000, MoreData = 0x800007D2;
    nint _query;

    public Pdh() => _ = PdhOpenQuery(null, 0, out _query);

    /// <returns>0 when this PC does not have the counter.</returns>
    public nint Add(string path) => PdhAddEnglishCounter(_query, path, 0, out var counter) == 0 ? counter : 0;

    public void Collect() => _ = PdhCollectQueryData(_query);

    /// <summary>One value per instance. Empty until two samples exist, or when the counter is missing.</summary>
    public List<(string Instance, double Value)> Read(nint counter)
    {
        var result = new List<(string, double)>();
        if (counter == 0) return result;
        int size = 0;
        if (PdhGetFormattedCounterArray(counter, FormatDouble | NoCap, ref size, out var count, 0) != MoreData) return result;
        var buffer = Marshal.AllocHGlobal(size);
        try
        {
            if (PdhGetFormattedCounterArray(counter, FormatDouble | NoCap, ref size, out count, buffer) != 0) return result;
            const int itemSize = 24; // name pointer, status, padding, value
            for (var i = 0; i < count; i++)
            {
                var item = buffer + i * itemSize;
                if ((uint)Marshal.ReadInt32(item, 8) > 1) continue; // not valid data
                result.Add((Marshal.PtrToStringUni(Marshal.ReadIntPtr(item)) ?? "", BitConverter.Int64BitsToDouble(Marshal.ReadInt64(item, 16))));
            }
        }
        finally { Marshal.FreeHGlobal(buffer); }
        return result;
    }

    public void Dispose()
    {
        if (_query != 0) _ = PdhCloseQuery(_query);
        _query = 0;
    }

    [DllImport("pdh.dll", CharSet = CharSet.Unicode, EntryPoint = "PdhOpenQueryW")]
    static extern uint PdhOpenQuery(string? source, nint user, out nint query);
    [DllImport("pdh.dll", CharSet = CharSet.Unicode, EntryPoint = "PdhAddEnglishCounterW")]
    static extern uint PdhAddEnglishCounter(nint query, string path, nint user, out nint counter);
    [DllImport("pdh.dll")]
    static extern uint PdhCollectQueryData(nint query);
    [DllImport("pdh.dll", EntryPoint = "PdhGetFormattedCounterArrayW")]
    static extern uint PdhGetFormattedCounterArray(nint counter, uint format, ref int size, out int count, nint buffer);
    [DllImport("pdh.dll")]
    static extern uint PdhCloseQuery(nint query);
}
