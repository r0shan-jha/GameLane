using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace GameLane;

/// <summary>Shows what game mode kept off the internet. The list stays after game mode turns off and is never saved.</summary>
public partial class BlockedPage : UserControl
{
    readonly ObservableCollection<BlockedRow> _rows = [];

    public BlockedPage()
    {
        InitializeComponent();
        List.ItemsSource = _rows;
        ShowState(false);
    }

    /// <summary>Raised when the user wants a blocked program to stay online.</summary>
    internal event Action<string>? Allow;

    internal int Count => _rows.Count;

    internal void Clear() => _rows.Clear();

    internal void ShowState(bool on)
    {
        var attempts = _rows.Sum(r => r.Count);
        Summary.Text = _rows.Count == 0 ? on ? "Nothing blocked yet" : "Nothing to show"
            : $"{_rows.Count} {(_rows.Count == 1 ? "program" : "programs")} blocked, {attempts} {(attempts == 1 ? "attempt" : "attempts")}";
        Info.Text = on ? "These programs tried to use the internet while game mode is on."
            : _rows.Count > 0 ? "Game mode is off, so these programs have internet again."
            : "Turn on game mode. Programs that try to use the internet then appear here.";
    }

    /// <param name="isAllowed">Says whether a path is ticked now.</param>
    internal void Update(IEnumerable<(string? Path, BlockedProgram Program)> blocked, Func<string, bool> isAllowed)
    {
        foreach (var (path, program) in blocked)
        {
            var row = _rows.FirstOrDefault(r => r.DevicePath == program.DevicePath);
            if (row is null) _rows.Add(row = new BlockedRow(program.DevicePath, path));
            row.Set(program, path is not null && isAllowed(path));
        }
    }

    internal void UpdateAllowed(Func<string, bool> isAllowed)
    {
        foreach (var row in _rows) row.SetAllowed(row.Path is not null && isAllowed(row.Path));
    }

    void Allow_Click(object sender, RoutedEventArgs e)
    {
        if (((FrameworkElement)sender).DataContext is BlockedRow { Path: { } path }) Allow?.Invoke(path);
    }
}

public sealed class BlockedRow(string devicePath, string? path) : INotifyPropertyChanged
{
    readonly bool _partOfWindows = path is null || Programs.IsPartOfWindows(path);
    bool _allowed;

    public event PropertyChangedEventHandler? PropertyChanged;

    public string DevicePath { get; } = devicePath;
    public string? Path { get; } = path;
    public string Name { get; } = path is not null ? Programs.DisplayName(path)
        : devicePath == "(unknown)" ? "Unknown program" : devicePath[(devicePath.LastIndexOf('\\') + 1)..];
    public string Kind { get; } = KnownPrograms.Kind(path ?? devicePath)
        ?? (path is not null && Programs.IsPartOfWindows(path) ? "Part of Windows" : path is null ? "" : "Other program");
    public ImageSource? Icon { get; } = path is null ? null : ProgramRow.LoadIcon(path);
    public int Count { get; private set; }
    public string Attempts { get; private set; } = "";
    /// <summary>Programs of Windows share files with Windows Update, so they have no button.</summary>
    public string ButtonText => _partOfWindows || !File.Exists(Path) ? "" : _allowed ? "Allowed" : "Allow";
    public bool CanAllow => !_allowed;

    internal void Set(BlockedProgram p, bool allowed)
    {
        if (p.Attempts != Count)
        {
            Count = p.Attempts;
            Attempts = $"{Count} {(Count == 1 ? "attempt" : "attempts")}, last at {p.Last:t} to {p.Address}";
            PropertyChanged?.Invoke(this, new(nameof(Attempts)));
        }
        SetAllowed(allowed);
    }

    internal void SetAllowed(bool allowed)
    {
        if (_allowed == allowed) return;
        _allowed = allowed;
        PropertyChanged?.Invoke(this, new(nameof(ButtonText)));
        PropertyChanged?.Invoke(this, new(nameof(CanAllow)));
    }
}
