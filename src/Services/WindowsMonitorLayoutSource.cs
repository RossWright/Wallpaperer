using Avalonia.Controls;
using RossWright.MetalInjection;
using Wallpaperer.Models;

namespace Wallpaperer.Services;

/// <summary>
/// Windows has no Mutter bus. The window system already reports each screen in
/// pixels, which is the layout IDesktopWallpaper spans across.
/// </summary>
[Singleton<IMonitorLayoutSource>]
public sealed class WindowsMonitorLayoutSource : IMonitorLayoutSource
{
    public Task<MonitorLayout> LoadAsync(
        Screens? screens,
        MonitorDiscovery discovery,
        CancellationToken cancellationToken)
    {
        var devices = screens is null ? [] : AvaloniaMonitorLayoutSource.FromScreens(screens);
        var warning = devices.Count == 0 ? "Could not read the monitor layout." : null;
        return Task.FromResult(new MonitorLayout(devices, warning));
    }
}
