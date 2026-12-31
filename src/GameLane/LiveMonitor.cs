using System.Windows.Threading;

namespace GameLane;

/// <summary>Takes a reading every 3 seconds while game mode is on or something on screen shows the readings.</summary>
internal sealed class LiveMonitor
{
    readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(3) };
    readonly HashSet<object> _watchers = [];
    LiveReadings? _live;
    bool _reading;

    public LiveMonitor() => _timer.Tick += async (_, _) => await Read();

    /// <summary>File names of the game's programs, which are not background tasks.</summary>
    public IReadOnlySet<string> GameFiles { get; set; } = new HashSet<string>();
    public bool ReadProcessorTemperature { get; set; }

    public Reading? Latest { get; private set; }

    /// <summary>The current session, or the last one after game mode turned off.</summary>
    public Session? Session { get; private set; }
    public bool InSession { get; private set; }

    public event Action? Updated;

    public async void Watch(object watcher, bool on)
    {
        if (!(on ? _watchers.Add(watcher) : _watchers.Remove(watcher))) return;
        if (_watchers.Count == 0) { _timer.Stop(); return; }
        _timer.Start();
        if (on) await Read();
    }

    public void SetSession(bool on)
    {
        if (on == InSession) return;
        InSession = on;
        if (on) Session = new Session();
        else Session?.End();
        Watch(this, on);
        Updated?.Invoke();
    }

    public async Task Read()
    {
        if (_reading) return;
        _reading = true;
        try
        {
            var (files, temperature, session) = (GameFiles, ReadProcessorTemperature, Session);
            Latest = await Task.Run(() =>
            {
                if (_live is null)
                {
                    _live = new LiveReadings();
                    Thread.Sleep(1000); // a rate needs two samples
                }
                return _live.Read(files, temperature);
            });
            // The first moments of a session can belong to a reading that started before it.
            if (InSession && Session == session) session!.Add(Latest);
        }
        // A sensor or driver error must never end game mode. The next tick tries again.
        catch (Exception e) { System.Diagnostics.Debug.WriteLine(e); }
        finally { _reading = false; }
        Updated?.Invoke();
    }
}
