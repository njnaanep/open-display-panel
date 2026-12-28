using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Odp.Core;
using Odp.Core.Windows;

namespace Odp.App;

/// <summary>Puts the parts together: one panel, one window, one flyout, one tray icon.</summary>
public partial class App : Application
{
    readonly DispatcherQueue _queue;
    readonly bool _startInTray;
    readonly string? _fake;
    Core.Panel? _panel;
    MainWindow? _window;
    TrayFlyout? _flyout;
    TrayIcon? _tray;
    bool _exiting;

    public App(DispatcherQueue queue, bool startInTray, string? fake)
    {
        (_queue, _startInTray, _fake) = (queue, startInTray, fake);
#if DEBUG
        if (_fake?.EndsWith("-light") == true) RequestedTheme = ApplicationTheme.Light;
#endif
        InitializeComponent();
        UnhandledException += (_, e) => Log.Error("unhandled", e.Exception);
    }

    protected override async void OnLaunched(LaunchActivatedEventArgs args)
    {
        string executable = Environment.ProcessPath!;
        string folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "OpenDisplayPanel");
        var startup = new StartupEntry(executable);
        var parts = new PanelParts(folder, TimeProvider.System, a => _queue.TryEnqueue(() => a()), new WindowsDisplay(),
            DisplayFinder.FindAllAsync, d => new DdcTransport(d.GdiName), (gdi, limit) => ModeGuard.Start(executable, gdi, limit),
            typeof(App).Assembly.GetName().Version!.ToString(3), Environment.OSVersion.Version.ToString());
#if DEBUG
        if (_fake is not null) (parts, startup) = Fakes.FakeParts.Make(parts, _fake);
#endif
        Log.Start(Path.Combine(parts.Folder, "logs"));
        _panel = new Core.Panel(parts);
        _window = new MainWindow(_panel, startup);
        _flyout = new TrayFlyout(_panel);
        _flyout.OpenPanel += input => _window.Open(input);
        _tray = new TrayIcon(_flyout.Handle);
        _tray.Clicked += _flyout.Toggle;
        _tray.OpenChosen += () => _window.Open();
        _tray.ExitChosen += Exit;
        _tray.DisplaysChanged += () => { if (_panel.Modes.Running is null) _ = _panel.Display.DisplaysChangedAsync(); };
        _tray.WokeUp += () => _ = _panel.Display.ResumeAsync();
        _flyout.Dismissed += _tray.Focus;
        _window.CloseRequested += () =>
        {
            if (_tray.IsShown) _window.AppWindow.Hide(); else Exit(); // never keep running unseen
        };
        if (!_startInTray || !_tray.IsShown) _window.Open();
        await _panel.StartAsync();
    }

    public static void ShowMainWindow()
    {
        if (Current is App app) app._queue.TryEnqueue(() => app._window?.Open());
    }

    new async void Exit()
    {
        if (_exiting) return;
        _exiting = true;
        _window?.AppWindow.Hide();
        _flyout?.AppWindow.Hide();
        try { if (_panel is not null) await _panel.DisposeAsync(); }
        finally
        {
            _tray?.Dispose();
            base.Exit();
        }
    }
}
