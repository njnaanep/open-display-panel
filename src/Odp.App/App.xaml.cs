using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;

namespace Odp.App;

public partial class App : Application
{
    readonly DispatcherQueue _queue;
    readonly bool _startInTray;
    Window? _window;

    public App(DispatcherQueue queue, bool startInTray)
    {
        _queue = queue;
        _startInTray = startInTray;
        InitializeComponent();
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        _window = new MainWindow();
        if (!_startInTray) _window.Activate();
    }

    public static void ShowMainWindow()
    {
        if (Current is App app) app._queue.TryEnqueue(() => app._window?.Activate());
    }
}
