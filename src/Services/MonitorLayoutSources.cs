using Avalonia.Controls;
using RossWright.MetalInjection;
using Wallpaperer.Models;

namespace Wallpaperer.Services;

public sealed record MonitorLayout(IReadOnlyList<MonitorDevice> Devices, string? Warning);

public interface IMonitorLayoutSource
{
    Task<MonitorLayout> LoadAsync(Screens? screens, MonitorDiscovery discovery, CancellationToken cancellationToken);
}

[Singleton<IMonitorLayoutSource>]
public sealed class GnomeMonitorLayoutSource(IProcessRunner processes) : IMonitorLayoutSource
{
    private readonly MutterMonitorLayoutSource _mutter = new(processes);

    public async Task<MonitorLayout> LoadAsync(
        Screens? screens,
        MonitorDiscovery discovery,
        CancellationToken cancellationToken)
    {
        IReadOnlyList<MonitorDevice> devices;
        string? warning = null;
        switch (discovery)
        {
            case MonitorDiscovery.Avalonia:
                devices = screens is null ? [] : AvaloniaMonitorLayoutSource.FromScreens(screens);
                break;
            case MonitorDiscovery.MonitorsFile:
                devices = MonitorsXmlLayout.TryLoad();
                if (devices.Count == 0)
                    warning = "Could not read the saved monitor layout.";
                break;
            default:
                try
                {
                    devices = await _mutter.LoadAsync(cancellationToken);
                }
                catch (Exception exception)
                {
                    devices = [];
                    warning = "Could not read the GNOME monitor layout.";
                    System.Diagnostics.Trace.WriteLine("Mutter layout failed: " + exception.Message);
                }

                break;
        }

        if (devices.Count == 0 && UserHome.IsSnap && screens is not null)
        {
            var fromWindow = AvaloniaMonitorLayoutSource.FromScreens(screens);
            if (fromWindow.Count > 0)
            {
                devices = fromWindow;
                warning = null;
            }
        }

        return new MonitorLayout(devices, warning);
    }
}

public sealed class MutterMonitorLayoutSource(IProcessRunner processes)
{
    public async Task<IReadOnlyList<MonitorDevice>> LoadAsync(CancellationToken cancellationToken)
    {
        var result = await processes.RunAsync(
            "busctl",
            [
                "--user",
                "--json=short",
                "call",
                "org.gnome.Mutter.DisplayConfig",
                "/org/gnome/Mutter/DisplayConfig",
                "org.gnome.Mutter.DisplayConfig",
                "GetCurrentState",
            ],
            cancellationToken);

        if (result.ExitCode != 0)
        {
            var detail = string.IsNullOrWhiteSpace(result.StandardError)
                ? $"busctl exited with code {result.ExitCode}."
                : result.StandardError.Trim();
            throw new InvalidOperationException(detail);
        }

        var live = MutterDisplayConfigParser.Parse(result.StandardOutput);
        if (live.Count == 0)
            throw new InvalidOperationException("GetCurrentState returned no monitors.");

        return live;
    }
}

public static class AvaloniaMonitorLayoutSource
{
    public static IReadOnlyList<MonitorDevice> FromScreens(Screens screens)
    {
        var devices = new List<MonitorDevice>();
        foreach (var screen in screens.All)
        {
            var bounds = screen.Bounds;
            var displayName = string.IsNullOrWhiteSpace(screen.DisplayName) ? "Display" : screen.DisplayName;
            // Bounds are already pixels. SpanLayout.Measure multiplies by Scale
            // to turn a logical layout into pixels, so the desktop scale must
            // not be applied again.
            devices.Add(new MonitorDevice(
                $"{displayName}@{bounds.X},{bounds.Y}",
                displayName,
                bounds.X,
                bounds.Y,
                bounds.Width,
                bounds.Height,
                1,
                screen.IsPrimary,
                bounds.Width,
                bounds.Height));
        }

        return devices;
    }
}
