using Avalonia;
using System;
using Velopack;
using Wallpaperer.Watcher;

namespace Wallpaperer;

class Program
{
    // Initialization code. Don't use any Avalonia, third-party APIs or any
    // SynchronizationContext-reliant code before AppMain is called: things aren't initialized
    // yet and stuff might break.
    [STAThread]
    public static void Main(string[] args)
    {
        var restarted = false;
        var installed = false;
        var velopack = VelopackApp.Build()
            .SetAutoApplyOnStartup(false)
            .OnFirstRun(_ => installed = true)
            .OnRestarted(_ => restarted = true);
        if (OperatingSystem.IsWindows())
            velopack.OnBeforeUninstallFastCallback(_ =>
            {
                if (OperatingSystem.IsWindows())
                    WatcherLauncher.DisableAutostart();
            });
        velopack.Run();

        if (args.Contains(WatcherLauncher.WatchFlag))
        {
            WatcherHost.Run();
            return;
        }

        if (restarted)
        {
            try
            {
                var store = new LayoutStore(LayoutStore.DefaultDirectory());
                if (store.HasMultiMonitorSetup())
                    WatcherLauncher.EnsureRunning(store.Directory);
            }
            catch (Exception exception)
            {
                System.Diagnostics.Trace.WriteLine("Could not restart the watcher: " + exception.Message);
            }
        }

        if (installed && OperatingSystem.IsWindows())
        {
            try
            {
                WatcherLauncher.ResumeAfterInstall(LayoutStore.DefaultDirectory());
            }
            catch (Exception exception)
            {
                System.Diagnostics.Trace.WriteLine("Could not resume the watcher: " + exception.Message);
            }
        }

        BuildAvaloniaApp()
            .StartWithClassicDesktopLifetime(args);
    }

    // Avalonia configuration, don't remove; also used by visual designer.
    public static AppBuilder BuildAvaloniaApp()
        => AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .With(new X11PlatformOptions { EnableSessionManagement = false })
#if DEBUG
            .WithDeveloperTools()
#endif
            .WithInterFont()
            .LogToTrace();
}
