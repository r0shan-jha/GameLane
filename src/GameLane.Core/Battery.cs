using System.Runtime.InteropServices;

namespace GameLane;

/// <param name="Watts">Above 0 while charging, below 0 while the battery is being used. Null when the PC does not report it.</param>
internal sealed record Battery(bool PluggedIn, double Percent, double? Watts)
{
    /// <summary>Null on a PC without a battery.</summary>
    public static Battery? Read()
    {
        const int systemBatteryState = 5;
        return CallNtPowerInformation(systemBatteryState, 0, 0, out var s, Marshal.SizeOf<State>()) == 0 && s.Present != 0 && s.MaxCapacity > 0
            ? new Battery(s.OnLine != 0, Math.Min(100, 100.0 * s.Remaining / s.MaxCapacity), s.Rate is 0 or int.MinValue ? null : s.Rate / 1000.0)
            : null;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct State // SYSTEM_BATTERY_STATE
    {
        public byte OnLine, Present, Charging, Discharging, Spare1, Spare2, Spare3, Tag;
        public uint MaxCapacity, Remaining;
        public int Rate;
        public uint EstimatedTime, Alert1, Alert2;
    }

    [DllImport("powrprof.dll")]
    static extern uint CallNtPowerInformation(int level, nint input, int inputSize, out State state, int size);
}
