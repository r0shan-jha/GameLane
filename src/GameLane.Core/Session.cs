namespace GameLane;

/// <summary>Collects the readings from the moment game mode turns on until it turns off. Kept in memory only.</summary>
internal sealed class Session
{
    public sealed class Track
    {
        double _sum;
        int _count;
        public double? Highest { get; private set; }
        public double? Average => _count == 0 ? null : _sum / _count;

        internal void Add(double? value)
        {
            if (value is not { } v) return;
            _sum += v;
            _count++;
            Highest = Math.Max(Highest ?? v, v);
        }
    }

    readonly long _start = Environment.TickCount64;
    long? _end;

    public TimeSpan Length => TimeSpan.FromMilliseconds((_end ?? Environment.TickCount64) - _start);
    public int Count { get; private set; }

    public Track ProcessorCelsius { get; } = new();
    public Track GraphicsCelsius { get; } = new();
    public Track ProcessorWatts { get; } = new();
    public Track GraphicsWatts { get; } = new();
    public Track ProcessorLoad { get; } = new();
    public Track GraphicsLoad { get; } = new();
    public Track Memory { get; } = new();

    public void Add(Reading r)
    {
        if (_end is not null) return;
        Count++;
        ProcessorCelsius.Add(r.ProcessorCelsius);
        GraphicsCelsius.Add(r.GraphicsCelsius);
        ProcessorWatts.Add(r.ProcessorWatts);
        GraphicsWatts.Add(r.GraphicsWatts);
        ProcessorLoad.Add(r.ProcessorLoad);
        GraphicsLoad.Add(r.GraphicsLoad);
        Memory.Add(r.MemoryPercent);
    }

    public void End() => _end ??= Environment.TickCount64;
}
