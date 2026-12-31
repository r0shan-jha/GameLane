using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;

namespace GameLane;

/// <summary>The apps that the user wants closed when game mode turns on.</summary>
public partial class CloseAppsPage : UserControl
{
    readonly ObservableCollection<ProgramRow> _rows = [];
    Settings _settings = new();
    List<ClosedApp> _closed = [];
    Func<string, bool> _canClose = _ => false;
    int _refresh;

    public CloseAppsPage()
    {
        InitializeComponent();
        List.ItemsSource = _rows;
        IsVisibleChanged += async (_, _) => { if (IsVisible) await Refresh(); };
    }

    Dictionary<string, string> Ticked => _settings.Close;

    /// <summary>Raised when the user changes a choice on this page.</summary>
    internal event Action? ChoiceChanged;

    /// <param name="settings">The saved choices. This page changes them.</param>
    internal void Attach(Settings settings)
    {
        _settings = settings;
        ReopenBox.IsChecked = settings.ReopenClosed;
    }

    /// <summary>Another game can need other apps, so the list depends on the game.</summary>
    internal async void SetGame(Func<string, bool> canClose)
    {
        _canClose = canClose;
        if (IsVisible) await Refresh();
    }

    /// <returns>A sentence for the user, or an empty text if no app had to close.</returns>
    internal async Task<string> CloseTicked()
    {
        var (keys, canClose) = (Ticked.Keys.ToArray(), _canClose);
        if (keys.Length == 0) return "";
        var (closed, open) = await Task.Run(() => AppCloser.Close(keys, canClose));
        _closed = closed;
        var text = closed.Count == 0 ? "" : $"Closed {Count(closed.Count)}.";
        if (open.Count > 0) text += $" Still open: {string.Join(", ", open.Select(k => Programs.DisplayName(Ticked.GetValueOrDefault(k, k))))}.";
        text = text.Trim();
        await ShowResult(text);
        return text;
    }

    /// <summary>Opens the apps that <see cref="CloseTicked"/> closed, if the user wants that.</summary>
    internal async Task Reopen()
    {
        var closed = _closed;
        _closed = [];
        if (closed.Count == 0) return;
        if (!_settings.ReopenClosed) { await ShowResult(""); return; }
        var failed = await Task.Run(() => AppOpener.Open(closed));
        var text = failed.Count == closed.Count ? "" : $"Opened {Count(closed.Count - failed.Count)} again.";
        if (failed.Count > 0) text += $" Could not open: {string.Join(", ", failed.Select(a => Programs.DisplayName(a.Path)))}.";
        await ShowResult(text.Trim());
        _ = RefreshLater();
    }

    /// <summary>An app is listed once it has a window, and that takes a moment after it starts.</summary>
    async Task RefreshLater()
    {
        await Task.Delay(TimeSpan.FromSeconds(3));
        if (IsVisible) await Refresh();
    }

    static string Count(int apps) => apps == 1 ? "1 app" : $"{apps} apps";

    async Task ShowResult(string text)
    {
        Result.Text = text;
        Result.Visibility = text == "" ? Visibility.Collapsed : Visibility.Visible;
        if (IsVisible) await Refresh();
    }

    async Task Refresh()
    {
        var turn = ++_refresh;
        var canClose = _canClose;
        var apps = await Task.Run(() => AppCloser.Find(canClose));
        if (turn != _refresh) return; // a newer refresh has started
        _rows.Clear();
        // Closing a tiny helper program gains nothing.
        foreach (var app in apps.Where(a => a.Megabytes >= 5 || Ticked.ContainsKey(a.Key)).OrderByDescending(a => a.Megabytes))
            Add(new ProgramRow(app.Path) { Status = $"{(KnownPrograms.Kind(app.Path) is { } kind ? kind + ", " : "")}{Size(app.Megabytes)}" });
        foreach (var (key, path) in Ticked.Where(t => canClose(t.Value) && apps.All(a => a.Key != t.Key)).OrderBy(t => t.Key).ToList())
            Add(new ProgramRow(path) { Status = "Not open" });

        static string Size(double megabytes) => megabytes < 1000 ? $"{megabytes:0} MB" : $"{megabytes / 1024:0.0} GB";
    }

    void Add(ProgramRow row)
    {
        row.Ticked = Ticked.ContainsKey(row.Key);
        row.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName != nameof(ProgramRow.Ticked) || row.Ticked == Ticked.ContainsKey(row.Key)) return;
            if (row.Ticked) Ticked[row.Key] = row.Path;
            else Ticked.Remove(row.Key);
            ChoiceChanged?.Invoke();
        };
        _rows.Add(row);
    }

    void TickExtras_Click(object sender, RoutedEventArgs e)
    {
        foreach (var row in _rows.Where(r => AppCloser.IsExtra(r.Path))) row.Ticked = true;
    }

    void Reopen_Changed(object sender, RoutedEventArgs e)
    {
        if (_settings.ReopenClosed == (ReopenBox.IsChecked == true)) return;
        _settings.ReopenClosed = ReopenBox.IsChecked == true;
        ChoiceChanged?.Invoke();
    }

    async void Refresh_Click(object sender, RoutedEventArgs e) => await Refresh();
}
