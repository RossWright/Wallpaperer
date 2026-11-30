using System.Diagnostics;

namespace Wallpaperer.Services;

public static class FileOpener
{
    public static void Open(string path)
    {
        using var process = Process.Start(Create(path));
    }

    public static void OpenFolder(string path)
    {
        var folder = Path.GetDirectoryName(path);
        if (string.IsNullOrEmpty(folder))
            return;

        Open(folder);
    }

    public static ProcessStartInfo Create(string path)
    {
        if (OperatingSystem.IsWindows())
            return new ProcessStartInfo(path) { UseShellExecute = true };

        var start = new ProcessStartInfo(OperatingSystem.IsMacOS() ? "open" : "xdg-open")
        {
            UseShellExecute = false,
        };
        start.ArgumentList.Add(path);
        return start;
    }
}
