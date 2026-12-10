using Microsoft.UI.Xaml;

namespace MyFF.App;

public partial class App : Application
{
    private static readonly string LogPath =
        Path.Combine(Path.GetTempPath(), "myff-startup.log");

    private Window? _window;

    public App()
    {
        UnhandledException += (_, e) => Log("UnhandledException", e.Exception);

        try
        {
            InitializeComponent();
        }
        catch (Exception ex)
        {
            Log("InitializeComponent", ex);
            throw;
        }
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        try
        {
            var window = new MainWindow();
            _window = window;
            window.Activate();

            // Bounds depend on the XamlRoot, which only exists once the window is up.
            window.DispatcherQueue.TryEnqueue(
                Microsoft.UI.Dispatching.DispatcherQueuePriority.Low,
                window.ApplyInitialBounds);
        }
        catch (Exception ex)
        {
            Log("OnLaunched", ex);
            throw;
        }
    }

    private static void Log(string stage, Exception ex)
    {
        try
        {
            File.AppendAllText(LogPath, $"[{DateTime.Now:O}] {stage}{Environment.NewLine}{ex}{Environment.NewLine}{Environment.NewLine}");
        }
        catch
        {
            // Logging must never mask the original failure.
        }
    }
}
