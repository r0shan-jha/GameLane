using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Microsoft.Win32;
using Forms = System.Windows.Forms;

namespace GameLane;

public partial class MainWindow : Window
{
    readonly string _settingsFolder;
    readonly string[]? _onlyBlock;
    readonly Settings _settings;
    readonly ObservableCollection<ProgramRow> _rows = [];
    readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(3) };
    readonly Forms.NotifyIcon _tray = new();
    readonly System.Drawing.Icon _offIcon = LoadIcon("off"), _onIcon = LoadIcon("on");

    readonly LiveMonitor _monitor = new();
    SmallWindow? _small;

    GameMode? _mode;
    HashSet<string> _gamePrograms = new(StringComparer.OrdinalIgnoreCase);
    bool _busy, _toldAboutTray;
    string _closeResult = "";
    Task _reopening = Task.CompletedTask;

    public MainWindow(string settingsFolder, string[]? onlyBlock)
    {
        _settingsFolder = settingsFolder;
        _onlyBlock = onlyBlock;
        _settings = Settings.Load(settingsFolder);
        InitializeComponent();
        Height = Math.Min(Height, SystemParameters.WorkArea.Height);
        ProgramList.ItemsSource = _rows;
        PcCheckView.ReadTemperature = _settings.ReadProcessorTemperature;
        PcCheckView.WantsSmallWindow = _settings.ShowSmallWindow;
        PcCheckView.Attach(_monitor);
        PcCheckView.ChoiceChanged += () =>
        {
            _settings.ReadProcessorTemperature = PcCheckView.ReadTemperature;
            _settings.ShowSmallWindow = PcCheckView.WantsSmallWindow;
            Save();
            UpdateReadings();
        };
        _monitor.Updated += ShowReadings;
        StateChanged += (_, _) => PcCheckView.UpdateWatching();
        PcCheckView.Checked += count => PcCheckTab.Header = count == 0 ? "PC check" : $"PC check ({count})";
        BlockedView.Allow += AllowBlocked;
        CloseAppsView.Attach(_settings);
        CloseAppsView.ChoiceChanged += Save;

        _tray.ContextMenuStrip = new Forms.ContextMenuStrip();
        _tray.ContextMenuStrip.Items.Add("Open GameLane", null, (_, _) => ShowFromTray());
        _tray.ContextMenuStrip.Items.Add("Turn on", null, (_, _) => Switch_Click(this, new RoutedEventArgs()));
        _tray.ContextMenuStrip.Items.Add("Quit", null, (_, _) => Quit());
        _tray.MouseClick += (_, e) => { if (e.Button == Forms.MouseButtons.Left) ShowFromTray(); };
        _tray.Visible = true;

        FillGames(_settings.SelectedGame);
        ShowState();
        _timer.Tick += async (_, _) => await ShowBlocked();
        Loaded += async (_, _) => await Task.WhenAll(RefreshPrograms(), PcCheckView.Check());
#if DEBUG
        // Fills the Blocked tab, so that a test without admin rights can check how it looks.
        if (Environment.GetEnvironmentVariable("GAMELANE_SAMPLE_BLOCKED") is { } sample)
            Loaded += (_, _) => ShowBlockedList(sample.Split(';').Select((p, i) =>
                (p.Contains('\\') ? p : null, new BlockedProgram(p, i * 7 + 1, DateTime.Now, "192.0.2.1:443"))).ToList());
#endif
    }

    Game? SelectedGame => GamePicker.SelectedItem as Game;

    // Game mode. It turns on only from this click.

    async void Switch_Click(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        if (_mode is not null) { TurnOff(); return; }
        if (SelectedGame is not { } game) { ShowFromTray(); return; }

        _busy = true;
        SwitchButton.IsEnabled = false;
        try
        {
            await _reopening; // apps from the last session may still be opening
            var ticked = _settings.Ticked.ToArray();
            var gamePrograms = await Task.Run(game.FindPrograms);
            // Before the internet goes off, so that an app can still save its work online.
            if (_settings.Close.Count > 0) StateInfo.Text = "Closing the apps you ticked...";
            _closeResult = await CloseAppsView.CloseTicked();
            _mode = await Task.Run(() => GameMode.TurnOn(
                gamePrograms, _onlyBlock, ticked.SelectMany(t => Programs.Resolve(t.Key, t.Value))));
            foreach (var row in _rows) row.WasBlocked = false;
            BlockedView.Clear();
            _timer.Start();
            if (_mode.Skipped.Count > 0)
                ShowError("These ticked programs could not be allowed and are offline:\n\n" + string.Join("\n", _mode.Skipped));
        }
        catch (Exception error)
        {
            ShowError("Game mode did not turn on. Your internet is unchanged.\n\n" + error.Message);
        }
        finally
        {
            if (_mode is null) _reopening = CloseAppsView.Reopen();
            _busy = false;
            ShowState();
        }
    }

    void TurnOff()
    {
        _timer.Stop();
        _mode?.Dispose();
        _mode = null;
        ShowState();
        _reopening = CloseAppsView.Reopen(); // the internet is back, so the apps can connect
    }

    void ShowState()
    {
        var on = _mode is not null;
        StateText.Text = on ? "Game mode is on" : "Game mode is off";
        StateInfo.Text = on
            ? ("Only the game and ticked programs have internet. " + _closeResult).TrimEnd()
            : "Every program has internet.";
        SwitchButton.Content = on ? "Turn off" : "Turn on";
        SwitchButton.IsEnabled = on || SelectedGame is not null;
        if (on) SwitchButton.ClearValue(StyleProperty);
        else SwitchButton.SetResourceReference(StyleProperty, "AccentButtonStyle");
        GamePicker.IsEnabled = AddGameButton.IsEnabled = RemoveGameButton.IsEnabled = !on;

        _tray.Icon = on ? _onIcon : _offIcon;
        _tray.ContextMenuStrip!.Items[1].Text = on ? "Turn off" : "Turn on";
        foreach (var row in _rows) UpdateStatus(row);
        ShowBlockedState();
        UpdateReadings();
    }

    /// <summary>Starts or ends the readings of a session, and opens or closes the small window.</summary>
    void UpdateReadings()
    {
        var on = _mode is not null;
#if DEBUG
        // Lets a test without admin rights see what a session looks like.
        on |= Environment.GetEnvironmentVariable("GAMELANE_SAMPLE_SESSION") is { } file && File.Exists(file);
#endif
        _monitor.ReadProcessorTemperature = PcCheckView.ReadTemperature;
        _monitor.SetSession(on);
        if (on && PcCheckView.WantsSmallWindow && _small is null)
        {
            _small = new SmallWindow(_settings.SmallWindowLeft, _settings.SmallWindowTop);
            _small.Moved += () => { (_settings.SmallWindowLeft, _settings.SmallWindowTop) = (_small?.Left, _small?.Top); Save(); };
            _small.Closed += (_, _) => _small = null;
            _small.Update(_monitor.Latest);
            _small.Show();
        }
        else if (!(on && PcCheckView.WantsSmallWindow)) _small?.Close();
        ShowReadings();
    }

    void ShowReadings()
    {
        _small?.Update(_monitor.Latest);
        var text = "GameLane: " + (_mode is not null ? "on" : "off");
        if (_monitor is { InSession: true, Latest: { } r })
            text += Line("CPU", r.ProcessorLoad, r.ProcessorCelsius, r.ProcessorWatts) + Line("GPU", r.GraphicsLoad, r.GraphicsCelsius, r.GraphicsWatts);
        _tray.Text = text;

        static string Line(string name, double? use, double? heat, double? power) =>
            $"\n{name}" + (use is null ? "" : $" {use:0}%") + (heat is null ? "" : $" {heat:0} °C") + (power is null ? "" : $" {power:0} W");
    }

    void ShowBlockedState()
    {
        BlockedView.ShowState(_mode is not null);
        BlockedTab.Header = BlockedView.Count == 0 ? "Blocked" : $"Blocked ({BlockedView.Count})";
    }

    void UpdateStatus(ProgramRow row) => row.Status = _mode is null
        ? row.Online ? "Online now" : ""
        : row.Ticked ? "Online" : row.WasBlocked ? "Blocked" : "Offline";

    // Games

    void FillGames(string? select)
    {
        GamePicker.Items.Clear();
        if (Valorant.IsInstalled) GamePicker.Items.Add(new Game("Valorant", null));
        foreach (var game in _settings.AddedGames) GamePicker.Items.Add(game);
        GamePicker.SelectedItem = GamePicker.Items.Cast<Game>().FirstOrDefault(g => g.Name == select)
            ?? GamePicker.Items.Cast<Game>().FirstOrDefault();
        if (SelectedGame is null) ShowGame();
    }

    void GamePicker_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (SelectedGame is not null) ShowGame();
    }

    void ShowGame()
    {
        RemoveGameButton.Visibility = SelectedGame?.Path is null ? Visibility.Collapsed : Visibility.Visible;
        _gamePrograms = new(StringComparer.OrdinalIgnoreCase);
        if (SelectedGame is not { } game)
            GameInfo.Text = "Add a game to begin.";
        else
            try
            {
                _gamePrograms.UnionWith(game.FindPrograms());
                GameInfo.Text = _gamePrograms.Count == 1
                    ? "1 game program always keeps internet."
                    : $"{_gamePrograms.Count} game programs always keep internet.";
                if (game.Path is not null) GameInfo.Text += " This game is untested, so try it outside ranked first.";
            }
            catch (Exception e) when (e is InvalidOperationException or IOException or UnauthorizedAccessException)
            {
                GameInfo.Text = e.Message;
            }
        // Valorant's launcher is one of its game programs. For other games the launcher is not known.
        var (programs, keepLaunchers) = (_gamePrograms, SelectedGame?.Path is not null);
        CloseAppsView.SetGame(path => AppCloser.CanClose(path, programs, keepLaunchers));
        _monitor.GameFiles = _gamePrograms.Select(Path.GetFileName).OfType<string>().ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var row in _rows.Where(r => _gamePrograms.Contains(r.Path)).ToList()) _rows.Remove(row);
        if (SelectedGame is not null && _settings.SelectedGame != SelectedGame.Name)
        {
            _settings.SelectedGame = SelectedGame.Name;
            Save();
        }
        ShowState();
    }

    void AddGame_Click(object sender, RoutedEventArgs e)
    {
        if (PickProgram("Choose the game's program") is not { } path) return;
        var name = Programs.DisplayName(path);
        var known = GamePicker.Items.Cast<Game>().FirstOrDefault(g => string.Equals(g.Path, path, StringComparison.OrdinalIgnoreCase));
        if (known is not null) { GamePicker.SelectedItem = known; return; }
        if (GamePicker.Items.Cast<Game>().Any(g => g.Name == name)) name = $"{name} ({Path.GetFileName(path)})";
        _settings.AddedGames.Add(new Game(name, path));
        Save();
        FillGames(name);
    }

    void RemoveGame_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedGame is not { Path: not null } game) return;
        _settings.AddedGames.Remove(game);
        Save();
        FillGames(null);
    }

    // The tick list

    async void Refresh_Click(object sender, RoutedEventArgs e) => await RefreshPrograms();

    async Task RefreshPrograms()
    {
        RefreshButton.IsEnabled = false;
        var saved = _settings.Ticked.Concat(_settings.Added).ToArray();
        var (running, kept) = await Task.Run(() => (
            Programs.Running(),
            saved.SelectMany(s => Programs.Resolve(s.Key, s.Value)).ToList()));

        var blocked = _rows.Where(r => r.WasBlocked).Select(r => r.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
        _rows.Clear();
        var paths = running.Keys.Concat(kept).Concat(blocked).Distinct(StringComparer.OrdinalIgnoreCase).Where(p => !IsHidden(p));
        // Two versions of one program share a key and one row.
        foreach (var row in paths.Select(p => new ProgramRow(p)).DistinctBy(r => r.Key).OrderBy(r => r.Name, StringComparer.CurrentCultureIgnoreCase))
        {
            row.Online = running.GetValueOrDefault(row.Path);
            row.WasBlocked = blocked.Contains(row.Path);
            AddRow(row);
        }
        RefreshButton.IsEnabled = true;
    }

    bool IsHidden(string path) => _gamePrograms.Contains(path)
        || string.Equals(path, Environment.ProcessPath, StringComparison.OrdinalIgnoreCase);

    void AddRow(ProgramRow row)
    {
        row.Ticked = _settings.Ticked.ContainsKey(row.Key);
        UpdateStatus(row);
        // Listening to the value, not to clicks, also covers screen readers.
        row.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(ProgramRow.Ticked)) ApplyTick(row); };
        _rows.Add(row);
    }

    void ApplyTick(ProgramRow row)
    {
        if (row.Ticked == _settings.Ticked.ContainsKey(row.Key)) return; // nothing changed
        try
        {
            if (_mode is not null)
                foreach (var path in Programs.Resolve(row.Key, row.Path))
                    if (row.Ticked) _mode.Allow(path); else _mode.Block(path);
            SaveTick(row);
            BlockedView.UpdateAllowed(IsTicked);
        }
        catch (InvalidOperationException error)
        {
            row.Ticked = !row.Ticked;
            ShowError($"{row.Name} was not changed.\n\n{error.Message}");
        }
        UpdateStatus(row);
    }

    bool IsTicked(string path) => _settings.Ticked.ContainsKey(Programs.Key(path));

    void AllowBlocked(string path)
    {
        var row = _rows.FirstOrDefault(r => r.Key == Programs.Key(path));
        if (row is null) AddRow(row = new ProgramRow(path));
        row.Ticked = true;
    }

    void SaveTick(ProgramRow row)
    {
        if (row.Ticked) _settings.Ticked[row.Key] = row.Path;
        else _settings.Ticked.Remove(row.Key);
        Save();
    }

    void AddProgram_Click(object sender, RoutedEventArgs e)
    {
        if (PickProgram("Choose a program to keep online") is not { } path) return;
        if (_gamePrograms.Contains(path)) { ShowError("The game already keeps this program online."); return; }
        if (Programs.IsPartOfWindows(path)) { ShowError("Programs that are part of Windows cannot be added."); return; }

        var row = _rows.FirstOrDefault(r => r.Key == Programs.Key(path));
        if (row is null) AddRow(row = new ProgramRow(path));
        _settings.Added[row.Key] = path;
        Save();
        row.Ticked = true;
        ProgramList.UpdateLayout();
        (ProgramList.ItemContainerGenerator.ContainerFromItem(row) as FrameworkElement)?.BringIntoView();
    }

    /// <summary>Fills the Blocked tab, and adds blocked programs to the tick list.</summary>
    async Task ShowBlocked()
    {
        if (_mode is not { } mode || _busy) return;
        _busy = true;
        try
        {
            var (blocked, paths) = await Task.Run(() =>
            {
                var all = mode.Blocked().Select(b => (Path: Programs.FromDevicePath(b.DevicePath), Program: b)).ToList();
                return (all, all.Select(b => b.Path).OfType<string>().Where(p => !Programs.IsPartOfWindows(p) && File.Exists(p)).ToList());
            });
            if (_mode != mode) return;
            ShowBlockedList(blocked);
            foreach (var path in paths.Where(p => !IsHidden(p)))
            {
                var row = _rows.FirstOrDefault(r => r.Key == Programs.Key(path));
                if (row is null) AddRow(row = new ProgramRow(path));
                row.WasBlocked = true;
                // A ticked program that updated itself now runs from a new path.
                if (row.Ticked) mode.Allow(path);
                UpdateStatus(row);
            }
        }
        catch (InvalidOperationException) { } // the next tick tries again
        finally { _busy = false; }
    }

    void ShowBlockedList(List<(string? Path, BlockedProgram Program)> blocked)
    {
        BlockedView.Update(blocked, IsTicked);
        ShowBlockedState();
    }

    // Window and tray

    internal void ShowFromTray()
    {
        Show();
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Activate();
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        base.OnClosing(e);
        if (_mode is null) { Quit(); return; }
        e.Cancel = true;
        Hide();
        if (_toldAboutTray) return;
        _toldAboutTray = true;
        _tray.ShowBalloonTip(5000, "Game mode is still on", "Click the tray icon to open GameLane and turn it off.", Forms.ToolTipIcon.Info);
    }

    async void Quit()
    {
        if (_mode is not null)
        {
            Hide();
            TurnOff();
            _tray.Visible = false;
            await Task.WhenAny(_reopening, Task.Delay(TimeSpan.FromSeconds(10)));
        }
        _tray.Dispose();
        Application.Current.Shutdown();
    }

    void Save()
    {
        try { _settings.Save(_settingsFolder); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { ShowError("Your choices could not be saved.\n\n" + e.Message); }
    }

    void ShowError(string text)
    {
        if (IsVisible) MessageBox.Show(this, text, "GameLane", MessageBoxButton.OK, MessageBoxImage.Warning);
        else MessageBox.Show(text, "GameLane", MessageBoxButton.OK, MessageBoxImage.Warning);
    }

    string? PickProgram(string title)
    {
        var dialog = new OpenFileDialog { Title = title, Filter = "Programs (*.exe)|*.exe" };
        return dialog.ShowDialog(this) == true ? dialog.FileName : null;
    }

    static System.Drawing.Icon LoadIcon(string name)
    {
        using var stream = Application.GetResourceStream(new Uri($"Assets/{name}.ico", UriKind.Relative)).Stream;
        return new System.Drawing.Icon(stream, Forms.SystemInformation.SmallIconSize);
    }
}
