using System.ComponentModel;
using System.Drawing;
using System.IO;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace GameLane;

/// <summary>One program in the tick list.</summary>
public sealed class ProgramRow(string path) : INotifyPropertyChanged
{
    bool _ticked;
    string _status = "";

    public event PropertyChangedEventHandler? PropertyChanged;

    public string Path { get; } = path;
    public string Key { get; } = Programs.Key(path);
    public string Name { get; } = Programs.DisplayName(path);
    public ImageSource? Icon { get; } = LoadIcon(path);
    public bool Online { get; set; }
    public bool WasBlocked { get; set; }

    public bool Ticked
    {
        get => _ticked;
        set { _ticked = value; PropertyChanged?.Invoke(this, new(nameof(Ticked))); }
    }

    public string Status
    {
        get => _status;
        set { if (_status != value) { _status = value; PropertyChanged?.Invoke(this, new(nameof(Status))); } }
    }

    internal static ImageSource? LoadIcon(string path)
    {
        try
        {
            using var icon = System.Drawing.Icon.ExtractAssociatedIcon(path);
            if (icon is null) return null;
            var image = Imaging.CreateBitmapSourceFromHIcon(icon.Handle, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
            image.Freeze();
            return image;
        }
        catch (Exception e) when (e is IOException or ArgumentException or UnauthorizedAccessException) { return null; }
    }
}
