using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;

namespace GameLane;

/// <summary>The apps that the user wants closed when game mode turns on.</summary>
public partial class CloseAppsPage : UserControl
{
    readonly ObservableCollection<ProgramRow> _rows = [];
    Dictionary<string, string> _ticked = [];
    Func<string, bool> _canClose = _ => false;
    int _refresh;

    public CloseAppsPage()
    {
        InitializeComponent();
        List.ItemsSource = _rows;
        IsVisibleChanged += async (_, _) => { if (IsVisible) await Refresh(); };
    }

    /// <summary>Raised when the user ticks or unticks an app.</summary>
    internal event Action? TickChanged;

    /// <param name="ticked">The saved ticks. This page changes them.</param>
    internal void Attach(Dictionary<string, string> ticked) => _ticked = ticked;

    /// <summary>Another game can need other apps, so the list depends on the game.</summary>
    internal async void SetGame(Func<string, bool> canClose)
    {
        _canClose = canClose;
        if (IsVisible) await Refresh();
    }

    /// <returns>A sentence for the user, or an empty text if no app had to close.</returns>
    internal async Task<string> CloseTicked()
    {
        var (keys, canClose) = (_ticked.Keys.ToArray(), _canClose);
        if (keys.Length == 0) return "";
        var (closed, open) = await Task.Run(() => AppCloser.Close(keys, canClose));
        var text = closed.Count == 0 ? "" : $"Closed {closed.Count} {(closed.Count == 1 ? "app" : "apps")}.";
        if (open.Count > 0) text += $" Still open: {string.Join(", ", open.Select(k => Programs.DisplayName(_ticked.GetValueOrDefault(k, k))))}.";
        Result.Text = text = text.Trim();
        Result.Visibility = text == "" ? Visibility.Collapsed : Visibility.Visible;
        if (IsVisible) await Refresh();
        return text;
    }

    async Task Refresh()
    {
        var turn = ++_refresh;
        var canClose = _canClose;
        var apps = await Task.Run(() => AppCloser.Find(canClose));
        if (turn != _refresh) return; // a newer refresh has started
        _rows.Clear();
        // Closing a tiny helper program gains nothing.
        foreach (var app in apps.Where(a => a.Megabytes >= 5 || _ticked.ContainsKey(a.Key)).OrderByDescending(a => a.Megabytes))
            Add(new ProgramRow(app.Path) { Status = $"{(KnownPrograms.Kind(app.Path) is { } kind ? kind + ", " : "")}{Size(app.Megabytes)}" });
        foreach (var (key, path) in _ticked.Where(t => canClose(t.Value) && apps.All(a => a.Key != t.Key)).OrderBy(t => t.Key).ToList())
            Add(new ProgramRow(path) { Status = "Not open" });

        static string Size(double megabytes) => megabytes < 1000 ? $"{megabytes:0} MB" : $"{megabytes / 1024:0.0} GB";
    }

    void Add(ProgramRow row)
    {
        row.Ticked = _ticked.ContainsKey(row.Key);
        row.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName != nameof(ProgramRow.Ticked) || row.Ticked == _ticked.ContainsKey(row.Key)) return;
            if (row.Ticked) _ticked[row.Key] = row.Path;
            else _ticked.Remove(row.Key);
            TickChanged?.Invoke();
        };
        _rows.Add(row);
    }

    void TickExtras_Click(object sender, RoutedEventArgs e)
    {
        foreach (var row in _rows.Where(r => AppCloser.IsExtra(r.Path))) row.Ticked = true;
    }

    async void Refresh_Click(object sender, RoutedEventArgs e) => await Refresh();
}
