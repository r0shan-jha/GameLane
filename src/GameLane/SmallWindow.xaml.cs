using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;

namespace GameLane;

/// <summary>
/// An ordinary window that stays on top and shows the readings during a game.
/// It draws nothing inside the game, is not see-through, and never takes the keyboard from the game.
/// </summary>
public partial class SmallWindow : Window
{
    sealed record Line(string Name, string Use, string Heat, string Power);

    /// <summary>Raised when the user has dragged the window.</summary>
    internal event Action? Moved;

    public SmallWindow(double? left, double? top)
    {
        InitializeComponent();
        SourceInitialized += (_, _) =>
        {
            const int extendedStyle = -20, noActivate = 0x08000000, toolWindow = 0x80;
            var handle = new WindowInteropHelper(this).Handle;
            _ = SetWindowLongPtr(handle, extendedStyle, GetWindowLongPtr(handle, extendedStyle) | noActivate | toolWindow);
        };
        Loaded += (_, _) =>
        {
            var area = SystemParameters.WorkArea;
            var screens = new Rect(SystemParameters.VirtualScreenLeft, SystemParameters.VirtualScreenTop, SystemParameters.VirtualScreenWidth, SystemParameters.VirtualScreenHeight);
            // The saved place can be on a screen that is no longer connected.
            var saved = left is { } x && top is { } y && screens.Contains(new Rect(x, y, ActualWidth, ActualHeight));
            Left = saved ? left!.Value : area.Right - ActualWidth - 16;
            Top = saved ? top!.Value : area.Top + (area.Height - ActualHeight) / 2;
        };
    }

    internal void Update(Reading? r) => Lines.ItemsSource = new[]
    {
        new Line("CPU", Text(r?.ProcessorLoad, "%"), Text(r?.ProcessorCelsius, " °C"), Text(r?.ProcessorWatts, " W")),
        new Line("GPU", Text(r?.GraphicsLoad, "%"), Text(r?.GraphicsCelsius, " °C"), Text(r?.GraphicsWatts, " W")),
        new Line("Memory", Text(r?.MemoryPercent, "%"), "", ""),
    };

    static string Text(double? value, string unit) => value is { } v ? $"{v:0}{unit}" : "";

    void Drag(object sender, MouseButtonEventArgs e)
    {
        DragMove();
        Moved?.Invoke();
    }

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
    static extern nint GetWindowLongPtr(nint window, int index);
    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")]
    static extern nint SetWindowLongPtr(nint window, int index, nint value);
}
