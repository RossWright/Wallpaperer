using System.Diagnostics;
using System.Runtime.Versioning;
using Microsoft.Win32;

namespace Wallpaperer.Watcher;

public static class WatcherLauncher
{
    public const string WatchFlag = "--watch";
    public const string ResumeFlag = "--resume-watch";
    public const string WatcherRole = "watcher";
    public const string WindowRole = "window";
    public const string AutostartFile = "wallpaperer-watcher.desktop";
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string RunValue = "WallpapererWatcher";
    private const string ApprovedKey = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run";

    /// <summary>The command that starts this copy of Wallpaperer, stable across updates.</summary>
    public static List<string> Command(string? processPath, string? appImage, string baseDirectory)
    {
        if (!string.IsNullOrEmpty(appImage))
            return [appImage];
        var path = processPath ?? Path.Combine(baseDirectory, "Wallpaperer");
        return Path.GetFileNameWithoutExtension(path) == "dotnet"
            ? [path, Path.Combine(baseDirectory, "Wallpaperer.dll")]
            : [path];
    }

    private static string? OwnAppImage()
    {
        var appDir = Environment.GetEnvironmentVariable("APPDIR");
        return !string.IsNullOrEmpty(appDir) && Environment.ProcessPath?.StartsWith(appDir, StringComparison.Ordinal) == true
            ? Environment.GetEnvironmentVariable("APPIMAGE")
            : null;
    }

    private static List<string> Command() => Command(Environment.ProcessPath, OwnAppImage(), AppContext.BaseDirectory);

    public static void Start(string? flag = null)
    {
        var command = Command();
        var info = new ProcessStartInfo(command[0]) { UseShellExecute = false, WorkingDirectory = Path.GetTempPath() };
        foreach (var argument in command.Skip(1))
            info.ArgumentList.Add(argument);
        if (flag is not null)
            info.ArgumentList.Add(flag);
        // Do not pass on the AppImage mount of the process that is exiting.
        if (OwnAppImage() is not null)
            foreach (var key in new[] { "APPDIR", "APPIMAGE", "ARGV0", "OWD" })
                info.Environment.Remove(key);
        using var process = Process.Start(info);
    }

    /// <summary>Starts the watcher and keeps it starting at login, if the user turned it on.</summary>
    public static void EnsureRunning(string directory)
    {
        if (!new LayoutStore(directory).WatcherEnabled)
            return;
        EnableAutostart();
        if (!LocalChannel.IsHosted(directory, WatcherRole))
            Start(WatchFlag);
    }

    public sealed class Control : IWatcherControl
    {
        public async Task StartAsync(string directory)
        {
            // Turning it on here overrides an earlier block in Task Manager or Settings.
            if (OperatingSystem.IsWindows())
            {
                using var approved = Registry.CurrentUser.OpenSubKey(ApprovedKey, writable: true);
                approved?.DeleteValue(RunValue, throwOnMissingValue: false);
            }

            EnsureRunning(directory);
            for (var i = 0; i < 100; i++)
            {
                if (LocalChannel.IsHosted(directory, WatcherRole))
                    return;
                await Task.Delay(100);
            }

            throw new InvalidOperationException("The background watcher did not start.");
        }

        async Task IWatcherControl.StopAsync(string directory)
        {
            DisableAutostart();
            await WatcherLauncher.StopAsync(directory);
            if (LocalChannel.IsHosted(directory, WatcherRole))
                throw new InvalidOperationException("The background watcher did not stop.");
        }
    }

    public static async Task StopAsync(string directory)
    {
        if (await LocalChannel.SendAsync(directory, WatcherRole, "quit", TimeSpan.FromSeconds(5)) is null)
            return;
        for (var i = 0; i < 50 && LocalChannel.IsHosted(directory, WatcherRole); i++)
            await Task.Delay(100);
    }

    public static string AutostartDirectory()
    {
        // The snap launcher points XDG_CONFIG_HOME at the real ~/.config, which snapd does not watch.
        var snapData = Environment.GetEnvironmentVariable("SNAP_USER_DATA");
        if (!string.IsNullOrEmpty(snapData))
            return Path.Combine(snapData, ".config", "autostart");
        var config = Environment.GetEnvironmentVariable("XDG_CONFIG_HOME");
        if (string.IsNullOrEmpty(config))
            config = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".config");
        return Path.Combine(config, "autostart");
    }

    /// <summary>
    /// Login starts this launcher, which lives with the user's Wallpaperer data.
    /// The desktop entry must not point at a build or install path that can disappear.
    /// </summary>
    public static string LauncherPath()
    {
        var snapCommon = Environment.GetEnvironmentVariable("SNAP_USER_COMMON");
        if (!string.IsNullOrEmpty(snapCommon))
            return Path.Combine(snapCommon, "start-watcher");
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        return Path.Combine(local, "wallpaperer", "start-watcher");
    }

    public static string DesktopEntry(string launcher) =>
        "[Desktop Entry]\nType=Application\nName=Wallpaperer monitor watcher\n" +
        "Comment=Keeps each monitor's wallpaper when the monitor layout changes\n" +
        $"Exec={Quote(launcher)}\n" +
        $"TryExec={launcher}\nIcon=wallpaperer\nTerminal=false\nNoDisplay=true\n" +
        "StartupNotify=false\nX-GNOME-Autostart-enabled=true\n";

    public static string LauncherScript(IReadOnlyList<string> command, string enabledPath)
    {
        var checks = string.Join("\n", command.Select(part =>
            $"if [ ! -e {ShellQuote(part)} ]; then\n  exit 0\nfi"));
        var exec = string.Join(' ', command.Select(ShellQuote)) + " " + WatchFlag;
        return "#!/bin/sh\n" +
            "# Starts the layout watcher at login. Missing files exit at once so GDM is never blocked.\n" +
            $"if [ ! -f {ShellQuote(enabledPath)} ]; then\n  exit 0\nfi\n" +
            checks + "\n" +
            $"exec {exec}\n";
    }

    private static string ShellQuote(string value) =>
        "'" + value.Replace("'", "'\\''", StringComparison.Ordinal) + "'";

    private static string Quote(string argument)
    {
        var escaped = argument.Replace("%", "%%");
        if (escaped.All(c => char.IsLetterOrDigit(c) || "/._-+".Contains(c)))
            return escaped;
        escaped = escaped.Replace("\\", "\\\\\\\\").Replace("\"", "\\\\\"").Replace("`", "\\\\`").Replace("$", "\\\\$");
        return $"\"{escaped}\"";
    }

    public static void EnableAutostart()
    {
        var command = Command();
        if (OperatingSystem.IsWindows())
        {
            using var key = Registry.CurrentUser.CreateSubKey(RunKey);
            key.SetValue(RunValue, string.Join(' ', command.Select(c => $"\"{c}\"")) + " " + WatchFlag);
            return;
        }

        var launcher = LauncherPath();
        var enabledPath = Path.Combine(LayoutStore.DefaultDirectory(), "watcher-enabled");
        var script = LauncherScript(command, enabledPath);
        Directory.CreateDirectory(Path.GetDirectoryName(launcher)!);
        if (!File.Exists(launcher) || File.ReadAllText(launcher) != script)
        {
            File.WriteAllText(launcher, script);
            if (!OperatingSystem.IsWindows())
                File.SetUnixFileMode(launcher,
                    UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute |
                    UnixFileMode.GroupRead | UnixFileMode.GroupExecute |
                    UnixFileMode.OtherRead | UnixFileMode.OtherExecute);
        }

        var directory = AutostartDirectory();
        var path = Path.Combine(directory, AutostartFile);
        var entry = DesktopEntry(launcher);
        if (File.Exists(path) && File.ReadAllText(path) == entry)
            return;
        Directory.CreateDirectory(directory);
        File.WriteAllText(path, entry);
    }

    /// <summary>
    /// Setup stops a running watcher. Starts it again only if the user turned it on
    /// in the app and its autostart entry is still active. Never writes that entry.
    /// </summary>
    [SupportedOSPlatform("windows")]
    public static void ResumeAfterInstall(string directory)
    {
        if (!new LayoutStore(directory).WatcherEnabled)
            return;
        using var run = Registry.CurrentUser.OpenSubKey(RunKey);
        if (run?.GetValue(RunValue) is not string)
            return;
        // An odd first byte means the user turned the entry off in Task Manager or Settings.
        using var approved = Registry.CurrentUser.OpenSubKey(ApprovedKey);
        if (approved?.GetValue(RunValue) is byte[] { Length: > 0 } state && (state[0] & 1) != 0)
            return;
        if (!LocalChannel.IsHosted(directory, WatcherRole))
            Start(WatchFlag);
    }

    /// <summary>
    /// Setup kills a watcher started from the install hook. Starts the resume
    /// after Setup has exited, still only when the user left the watcher on.
    /// </summary>
    [SupportedOSPlatform("windows")]
    public static void ScheduleResumeAfterInstall()
    {
        var exe = Command()[0];
        var start = new ProcessStartInfo
        {
            FileName = "cmd.exe",
            Arguments = "/d /c ping -n 4 127.0.0.1 >nul & start \"\" \"" + exe + "\" " + ResumeFlag,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        Process.Start(start);
    }

    public static void DisableAutostart()
    {
        if (OperatingSystem.IsWindows())
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKey, writable: true);
            key?.DeleteValue(RunValue, throwOnMissingValue: false);
            return;
        }

        var path = Path.Combine(AutostartDirectory(), AutostartFile);
        if (File.Exists(path))
            File.Delete(path);
        var launcher = LauncherPath();
        if (File.Exists(launcher))
            File.Delete(launcher);
    }
}
