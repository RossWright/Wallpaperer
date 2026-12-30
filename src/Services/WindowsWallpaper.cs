using System.Runtime.InteropServices;
using RossWright.MetalInjection;

namespace Wallpaperer.Services;

[Singleton<IWallpaperApplier>]
public sealed class WindowsWallpaperApplier : IWallpaperApplier
{
    public Task ApplyAsync(string imagePath, CancellationToken cancellationToken)
    {
        if (!File.Exists(imagePath))
            throw new WallpaperApplyException($"Wallpaper file is missing: {imagePath}");
        if (!OperatingSystem.IsWindows())
            throw new PlatformNotSupportedException("The Windows wallpaper applier only runs on Windows.");

        ApplyOnWindows(imagePath);
        return Task.CompletedTask;
    }

    /// <summary>Points the desktop at a moved copy of the wallpaper it shows, keeping its position.</summary>
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    internal static void Repoint(Func<string, string?> moved)
    {
        var wallpaper = DesktopWallpaper.Create();
        try
        {
            var path = wallpaper.GetWallpaper(null);
            if (!string.IsNullOrWhiteSpace(path) && moved(path) is { } target)
                wallpaper.SetWallpaper(null, target);
        }
        finally
        {
            Marshal.ReleaseComObject(wallpaper);
        }
    }

    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private static void ApplyOnWindows(string imagePath)
    {
        try
        {
            var wallpaper = DesktopWallpaper.Create();
            try
            {
                wallpaper.SetWallpaper(null, imagePath);
                wallpaper.SetPosition(DesktopWallpaperPosition.Span);
            }
            finally
            {
                Marshal.ReleaseComObject(wallpaper);
            }
        }
        catch (Exception exception)
        {
            throw new WallpaperApplyException("Could not set the Windows wallpaper. " + exception.Message);
        }
    }
}

[Singleton<ICurrentWallpaperSource>]
public sealed class WindowsCurrentWallpaperSource : ICurrentWallpaperSource
{
    public Task<CurrentWallpapers> ReadAsync(CancellationToken cancellationToken)
    {
        string? path = null;
        string? options = null;
        if (OperatingSystem.IsWindows())
            (path, options) = ReadOnWindows();

        if (string.IsNullOrWhiteSpace(path))
            path = null;
        return Task.FromResult(new CurrentWallpapers(new WallpaperPicture(path, options)));
    }

    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private static (string? Path, string? Options) ReadOnWindows()
    {
        try
        {
            var wallpaper = DesktopWallpaper.Create();
            try
            {
                var path = wallpaper.GetWallpaper(null);
                wallpaper.GetPosition(out var position);
                var options = position == DesktopWallpaperPosition.Span ? "spanned" : position.ToString();
                return (path, options);
            }
            finally
            {
                Marshal.ReleaseComObject(wallpaper);
            }
        }
        catch (Exception exception)
        {
            System.Diagnostics.Trace.WriteLine("Windows wallpaper read failed: " + exception.Message);
            return (null, null);
        }
    }
}

internal enum DesktopWallpaperPosition
{
    Center = 0,
    Tile = 1,
    Stretch = 2,
    Fit = 3,
    Fill = 4,
    Span = 5,
}

[ComImport]
[Guid("B92B56A9-8B55-4E14-9A89-0199BBB6F93B")]
[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IDesktopWallpaper
{
    void SetWallpaper([MarshalAs(UnmanagedType.LPWStr)] string? monitorId, [MarshalAs(UnmanagedType.LPWStr)] string wallpaper);

    [return: MarshalAs(UnmanagedType.LPWStr)]
    string? GetWallpaper([MarshalAs(UnmanagedType.LPWStr)] string? monitorId);

    void GetMonitorDevicePathAt(uint monitorIndex, [MarshalAs(UnmanagedType.LPWStr)] out string monitorId);

    void GetMonitorDevicePathCount(out uint count);

    void GetMonitorRect([MarshalAs(UnmanagedType.LPWStr)] string monitorId, out DesktopWallpaperRect rect);

    void SetBackgroundColor(uint color);

    void GetBackgroundColor(out uint color);

    void SetPosition(DesktopWallpaperPosition position);

    void GetPosition(out DesktopWallpaperPosition position);
}

[StructLayout(LayoutKind.Sequential)]
internal struct DesktopWallpaperRect
{
    public int Left;
    public int Top;
    public int Right;
    public int Bottom;
}

internal static class DesktopWallpaper
{
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    public static IDesktopWallpaper Create()
    {
        var type = Type.GetTypeFromCLSID(new Guid("C2CF3110-460E-4FC1-B9D0-8A1C0C9CC4BD"), throwOnError: true)
            ?? throw new InvalidOperationException("Desktop wallpaper is not available.");
        return (IDesktopWallpaper)Activator.CreateInstance(type)!;
    }
}
