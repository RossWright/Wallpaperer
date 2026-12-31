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
        {
            velopack.OnBeforeUninstallFastCallback(_ =>
            {
                if (OperatingSystem.IsWindows())
                    WatcherLauncher.DisableAutostart();
            });
            // Setup kills a watcher started here, and a silent repair does not open
            // the window, so resume again after Setup exits.
            velopack.OnAfterInstallFastCallback(_ =>
            {
                if (!OperatingSystem.IsWindows())
                    return;
                try
                {
                    WatcherLauncher.ScheduleResumeAfterInstall();
                }
                catch (Exception exception)
                {
                    System.Diagnostics.Trace.WriteLine("Could not resume the watcher: " + exception.Message);
                }
            });
        }
        velopack.Run();

        if (args.Contains(WatcherLauncher.WatchFlag))
        {
            WatcherHost.Run();
            return;
        }

        if (args.Contains(WatcherLauncher.ResumeFlag))
        {
            if (OperatingSystem.IsWindows())
                WatcherLauncher.ResumeAfterInstall(LayoutStore.DefaultDirectory());
            return;
        }

        if (restarted)
        {
            try
            {
                WatcherLauncher.EnsureRunning(LayoutStore.DefaultDirectory());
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
