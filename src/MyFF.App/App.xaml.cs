using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;

namespace MyFF.App;

public partial class App : Application
{
    private MainWindow? _window;

    public App()
    {
        InitializeComponent();
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        _window = new MainWindow();
        _window.Activate();
        _window.DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, _window.ApplyInitialBounds);
    }
}
