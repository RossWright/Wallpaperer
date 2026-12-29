using Microsoft.Extensions.DependencyInjection;
using RossWright;
using RossWright.MetalInjection;
using Wallpaperer.Services;
using Wallpaperer.ViewModels;
using Wallpaperer.Watcher;

namespace Wallpaperer;

public static class AppServices
{
    private static IServiceProvider? _provider;

    public static IServiceProvider Provider => _provider ??= CreateProvider();

    public static IServiceProvider CreateProvider()
    {
        var services = new ServiceCollection();
        services.AddSingleton(UiSettingsStore.Load(UiSettingsStore.DefaultPath()));
        services.AddSingleton(new ThumbnailCache(ThumbnailCache.DefaultDirectory()));
        services.AddSingleton(new PictureCatalogStore(PictureCatalogStore.DefaultPath()));
        services.AddSingleton<ILayoutMemory>(LayoutMemory.CreateDefault());
        return services.BuildMetalInjectionServiceProvider(options =>
        {
            options.SetEntryAssembly(typeof(AppServices).Assembly);
            options.ScanAssembly(typeof(AppServices).Assembly);
            if (OperatingSystem.IsWindows())
            {
                options.Ignore<GnomeWallpaperApplier>();
                options.Ignore<GnomeCurrentWallpaperSource>();
                options.Ignore<GnomeDesktopPreview>();
                options.Ignore<GnomeMonitorLayoutSource>();
                options.Ignore<LinuxPictureRoot>();
            }
            else
            {
                options.Ignore<WindowsWallpaperApplier>();
                options.Ignore<WindowsCurrentWallpaperSource>();
                options.Ignore<WindowsDesktopPreview>();
                options.Ignore<WindowsMonitorLayoutSource>();
                options.Ignore<WindowsPictureRoot>();
            }
        });
    }
}
