using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.Windows.AppLifecycle;
using Odp.Core;
using Odp.Core.Windows;
using Windows.Win32;

namespace Odp.App;

public static class Program
{
    [STAThread]
    static int Main(string[] args)
    {
        // Never load libraries from the current folder. The stricter SetDefaultDllDirectories keeps WinUI from finding its resources.
        PInvoke.SetDllDirectory("");
        if (args is ["--guard", ..]) return ModeGuard.Run(args, new WindowsDisplay(), Console.In, Console.Out);

        WinRT.ComWrappersSupport.InitializeComWrappers();
        string? fake = null;
#if DEBUG
        fake = args.FirstOrDefault(a => a.StartsWith("--fake=", StringComparison.Ordinal))?[7..];
        if (fake is not null) AppDomain.CurrentDomain.FirstChanceException += (_, e) => Console.Error.WriteLine($"{e.Exception.GetType().Name}: {e.Exception.Message}");
#endif
        var main = AppInstance.FindOrRegisterForKey(fake is null ? "OpenDisplayPanel" : "OpenDisplayPanel.Fake." + fake);
        if (!main.IsCurrent)
        {
            // Wait on a worker thread, because this thread is STA and must not block on COM itself.
            var activation = AppInstance.GetCurrent().GetActivatedEventArgs();
            Task.Run(() => main.RedirectActivationToAsync(activation).AsTask()).Wait(TimeSpan.FromSeconds(5));
            return 0;
        }
        main.Activated += (_, _) => App.ShowMainWindow();
        Application.Start(p =>
        {
            var queue = DispatcherQueue.GetForCurrentThread();
            SynchronizationContext.SetSynchronizationContext(new DispatcherQueueSynchronizationContext(queue));
            _ = new App(queue, args.Contains("--tray"), fake);
        });
        return 0;
    }
}
