using System.IO;
using System.Windows;

namespace GameLane;

public partial class App : Application
{
    EventWaitHandle? _showWindow;
    Mutex? _running;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        // A second start shows the window that is already open.
        _showWindow = new EventWaitHandle(false, EventResetMode.AutoReset, "GameLane.ShowWindow", out var first);
        if (!first)
        {
            _showWindow.Set();
            Shutdown();
            return;
        }
        // The installer looks for this name and asks the user to close GameLane first.
        _running = new Mutex(false, "GameLane.Running");

        var folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "GameLane");
        string[]? onlyBlock = null;
#if DEBUG
        // Tests use these to leave the user's settings and other traffic alone.
        folder = Environment.GetEnvironmentVariable("GAMELANE_SETTINGS") ?? folder;
        onlyBlock = Environment.GetEnvironmentVariable("GAMELANE_ONLY_BLOCK")?.Split(';');
#endif
        var window = new MainWindow(folder, onlyBlock);
        MainWindow = window;
        window.Show();

        ThreadPool.RegisterWaitForSingleObject(_showWindow, (_, _) => Dispatcher.BeginInvoke(window.ShowFromTray), null, Timeout.Infinite, false);
    }
}
