using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;

namespace GameLane;

/// <summary>Shows the live readings, the checks and the busy background programs. It changes nothing on the PC.</summary>
public partial class PcCheckPage : UserControl
{
    sealed record Tile(string Name, string Value);
    sealed record BusyRow(string Name, string Kind, string Use);
    sealed record CheckRow(string Glyph, string LevelName, string Title, string Detail, string? LinkText, string? Link);

    LiveMonitor? _monitor;

    public PcCheckPage()
    {
        InitializeComponent();
        TemperatureBox.Visibility = CanReadTemperature ? Visibility.Visible : Visibility.Collapsed;
        ShowReading(null);
        IsVisibleChanged += (_, _) => { ShowLatest(); UpdateWatching(); };
    }

    internal void Attach(LiveMonitor monitor)
    {
        _monitor = monitor;
        monitor.Updated += ShowLatest;
    }

    static bool CanReadTemperature { get; } = ProcessorTemperature.Supported && ProcessorTemperature.Installed;

    internal bool ReadTemperature { get => CanReadTemperature && TemperatureBox.IsChecked == true; set => TemperatureBox.IsChecked = value; }

    internal bool WantsSmallWindow { get => SmallWindowBox.IsChecked == true; set => SmallWindowBox.IsChecked = value; }

    /// <summary>Raised when the user ticks or unticks the processor temperature or the small window.</summary>
    internal event Action? ChoiceChanged;

    /// <summary>Raised after a check with the number of things to fix or look at.</summary>
    internal event Action<int>? Checked;

    internal async Task Check()
    {
        CheckButton.IsEnabled = false;
        Summary.Text = "Checking this PC";
        var checks = await PcCheck.Run();
        Checks.ItemsSource = checks.Select(c =>
        {
            var (glyph, level) = c.Level switch
            {
                CheckLevel.Fix => ("\uEA39", "Fix this"),
                CheckLevel.Look => ("\uE7BA", "Worth a look"),
                CheckLevel.Good => ("\uE73E", "Good"),
                _ => ("\uE9CE", "Not checked"),
            };
            return new CheckRow(glyph, level, c.Title, c.Detail, c.LinkText, c.Link);
        }).ToList();
        var (fix, look) = (checks.Count(c => c.Level == CheckLevel.Fix), checks.Count(c => c.Level == CheckLevel.Look));
        Summary.Text = (fix, look) switch
        {
            (0, 0) => "No problem found",
            (0, _) => $"{look} {(look == 1 ? "thing" : "things")} worth a look",
            (_, 0) => $"{fix} {(fix == 1 ? "thing" : "things")} to fix",
            _ => $"{fix} to fix, {look} worth a look",
        };
        CheckButton.IsEnabled = true;
        Checked?.Invoke(fix + look);
    }

    /// <summary>The page takes readings only while it can be seen. Game mode takes them on its own.</summary>
    internal void UpdateWatching() => _monitor?.Watch(this, IsVisible && Window.GetWindow(this)?.WindowState != WindowState.Minimized);

    void ShowLatest()
    {
        if (!IsVisible) return;
        ShowReading(_monitor?.Latest);
        ShowSession();
    }

    void ShowSession()
    {
        if (_monitor?.Session is not { Count: > 0 } session) { SessionPanel.Visibility = Visibility.Collapsed; return; }
        SessionPanel.Visibility = Visibility.Visible;
        var minutes = (int)session.Length.TotalMinutes;
        var length = minutes < 1 ? "under a minute" : minutes < 60 ? $"{minutes} min" : $"{minutes / 60} h {minutes % 60} min";
        SessionTitle.Text = (_monitor.InSession ? "This session, " : "Last session, ") + length;
        SessionRows.ItemsSource = new[]
        {
            Row("Processor temperature", session.ProcessorCelsius, " °C"),
            Row("Graphics temperature", session.GraphicsCelsius, " °C"),
            Row("Processor power", session.ProcessorWatts, " W"),
            Row("Graphics power", session.GraphicsWatts, " W"),
            Row("Processor use", session.ProcessorLoad, "%"),
            Row("Graphics use", session.GraphicsLoad, "%"),
            Row("Memory use", session.Memory, "%"),
        }.OfType<Tile>().ToList();

        static Tile? Row(string name, Session.Track t, string unit) =>
            t.Average is { } average ? new Tile(name, $"average {average:0}{unit}, highest {t.Highest:0}{unit}") : null;
    }

    void ShowReading(Reading? r)
    {
        var tiles = new List<Tile>
        {
            new("Processor power", Text(r?.ProcessorWatts, "W")),
            new("Graphics power", Text(r?.GraphicsWatts, "W")),
            new("Graphics temperature", Text(r?.GraphicsCelsius, "°C")),
            new("Processor use", Text(r?.ProcessorLoad, "%")),
            new("Graphics use", Text(r?.GraphicsLoad, "%")),
            new("Memory use", Text(r?.MemoryPercent, "%")),
        };
        if (ReadTemperature) tiles.Insert(1, new("Processor temperature", Text(r?.ProcessorCelsius, "°C")));
        TemperatureInfo.Text = !ProcessorTemperature.Supported ? "Windows does not share processor temperature or the power drawn from the wall, so they are not shown."
            : !CanReadTemperature ? "Processor temperature needs the PawnIO driver. The GameLane setup can install it, or you can get it from pawnio.eu. Restart GameLane afterwards. Power drawn from the wall is not shared."
            : ReadTemperature && r?.TemperatureProblem is { } problem ? problem
            : "PawnIO is a driver that is installed on this PC. If this is ticked, GameLane also reads it during a match. Riot has not said whether it accepts that.";
        if (r?.Battery is { } battery)
        {
            tiles.Add(new("Battery", Text(battery.Percent, "%")));
            tiles.Add(new(battery.Watts < 0 ? "Battery drain" : "Battery charging", Text(battery.Watts is { } w ? Math.Abs(w) : null, "W")));
            tiles.Add(new("Charger", battery.PluggedIn ? "Connected" : "Not connected"));
        }
        Tiles.ItemsSource = tiles;

        var busy = r?.Busy.Take(8).Select(t => new BusyRow(t.Name, t.Kind ?? "", string.Join("   ", new[]
        {
            t.Processor >= 1 ? $"CPU {t.Processor:0}%" : null,
            t.Graphics >= 1 ? $"GPU {t.Graphics:0}%" : null,
            t.Disk >= 1 ? $"Disk {t.Disk:0} MB/s" : null,
        }.OfType<string>()))).ToList() ?? [];
        Busy.ItemsSource = busy;
        BusyInfo.Text = r is null ? "Measuring" : busy.Count == 0 ? "No background program uses much of the PC." : "These share the PC with your game.";

        string Text(double? value, string unit) => value is { } v ? unit == "%" ? $"{v:0}%" : $"{v:0} {unit}" : r is null ? "..." : "Not shared";
    }

    async void Temperature_Changed(object sender, RoutedEventArgs e)
    {
        ChoiceChanged?.Invoke();
        if (IsVisible && _monitor is not null) await _monitor.Read();
    }

    void SmallWindow_Changed(object sender, RoutedEventArgs e) => ChoiceChanged?.Invoke();

    async void Check_Click(object sender, RoutedEventArgs e) => await Check();

    void Link_Click(object sender, RoutedEventArgs e)
    {
        if (((FrameworkElement)sender).DataContext is CheckRow { Link: { } link }) Open(link);
    }

    void TaskManager_Click(object sender, RoutedEventArgs e) => Open("taskmgr.exe");

    void Open(string link)
    {
        try
        {
            // Explorer opens pages without GameLane's admin rights, so a browser does not get them.
            if (link.Contains(':')) Process.Start(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe"), $"\"{link}\"").Dispose();
            else Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, link)) { UseShellExecute = true })?.Dispose();
        }
        catch (Exception error) when (error is Win32Exception or FileNotFoundException)
        {
            MessageBox.Show($"This could not be opened.\n\n{error.Message}", "GameLane", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }
}
