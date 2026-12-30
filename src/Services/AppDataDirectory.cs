using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Wallpaperer.Services;

/// <summary>Where saved wallpapers, settings and the picture catalog live.</summary>
public static class AppDataDirectory
{
    private static readonly string[] JsonFiles = ["ui-settings.json", "picture-catalog.json"];

    public static string Default() => Choose(
        OperatingSystem.IsWindows(),
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData));

    /// <summary>
    /// On Windows, %LocalAppData%\Wallpaperer is the folder Velopack installs into
    /// and replaces on reinstall, so user data goes to roaming AppData.
    /// </summary>
    public static string Choose(bool windows, string roaming, string local) =>
        windows ? Path.Combine(roaming, "Wallpaperer") : Path.Combine(local, "wallpaperer");

    /// <summary>Moves data that earlier Windows versions kept in the install folder.</summary>
    public static void MigrateLegacyWindowsData()
    {
        if (!OperatingSystem.IsWindows())
            return;
        try
        {
            var legacy = Choose(false, "", Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData));
            if (!Directory.Exists(legacy))
                return;
            Migrate(legacy, Default(), moved =>
            {
                if (OperatingSystem.IsWindows())
                    WindowsWallpaperApplier.Repoint(moved);
            });
        }
        catch (Exception exception)
        {
            // Whatever is left is tried again on the next start.
            Trace.WriteLine("Could not move Wallpaperer data: " + exception.Message);
        }
    }

    /// <param name="beforeRemoving">Called with a path mapping once copies exist and before originals go.</param>
    public static void Migrate(string from, string to, Action<Func<string, string?>> beforeRemoving)
    {
        if (!Directory.Exists(from))
            return;
        from = Path.GetFullPath(from);
        to = Path.GetFullPath(to);

        var images = Directory.EnumerateFiles(from, "*.jpg").Where(path => WallpaperHistory.IsSavedWallpaper(path, from)).ToList();
        var json = JsonFiles.Select(name => Path.Combine(from, name)).Where(File.Exists).ToList();
        if (images.Count == 0 && json.Count == 0)
            return;

        string? Map(string path)
        {
            try
            {
                if (!Path.IsPathFullyQualified(path))
                    return null;
                var full = Path.GetFullPath(path);
                var folder = Path.GetDirectoryName(full);
                if (string.Equals(full.TrimEnd(Path.DirectorySeparatorChar), from, StringComparison.OrdinalIgnoreCase))
                    return to;
                return string.Equals(folder, from, StringComparison.OrdinalIgnoreCase)
                    && WallpaperHistory.IsSavedWallpaper(Path.Combine(from, Path.GetFileName(full)), from)
                        ? Path.Combine(to, Path.GetFileName(full))
                        : null;
            }
            catch (Exception exception) when (exception is ArgumentException or NotSupportedException or PathTooLongException)
            {
                return null;
            }
        }

        Directory.CreateDirectory(to);
        var copied = new List<string>();
        foreach (var image in images)
        {
            var target = Path.Combine(to, Path.GetFileName(image));
            if (File.Exists(target))
            {
                // Finish an interrupted move, but never discard a different picture.
                if (new FileInfo(target).Length == new FileInfo(image).Length)
                    copied.Add(image);
                continue;
            }

            var temp = target + ".tmp";
            File.Copy(image, temp, overwrite: true);
            File.SetLastWriteTimeUtc(temp, File.GetLastWriteTimeUtc(image));
            File.Move(temp, target);
            copied.Add(image);
        }

        foreach (var file in json)
        {
            var target = Path.Combine(to, Path.GetFileName(file));
            if (!File.Exists(target))
            {
                var text = File.ReadAllText(file);
                try
                {
                    var root = JsonNode.Parse(text);
                    Rewrite(root, Map);
                    text = root?.ToJsonString(new JsonSerializerOptions { WriteIndented = file.EndsWith("ui-settings.json", StringComparison.Ordinal) }) ?? text;
                }
                catch (JsonException)
                {
                }

                File.WriteAllText(target + ".tmp", text);
                File.Move(target + ".tmp", target);
            }

            copied.Add(file);
        }

        beforeRemoving(path => Map(path) is { } mapped && File.Exists(mapped) ? mapped : null);
        foreach (var file in copied)
            File.Delete(file);
    }

    private static void Rewrite(JsonNode? node, Func<string, string?> map)
    {
        string? Mapped(JsonNode? child) =>
            child is JsonValue value && value.TryGetValue<string>(out var text) ? map(text) : null;

        switch (node)
        {
            case JsonObject obj:
                foreach (var (key, child) in obj.ToList())
                {
                    if (Mapped(child) is { } mapped)
                        obj[key] = mapped;
                    else
                        Rewrite(child, map);
                }

                break;
            case JsonArray array:
                for (var i = 0; i < array.Count; i++)
                {
                    if (Mapped(array[i]) is { } mapped)
                        array[i] = mapped;
                    else
                        Rewrite(array[i], map);
                }

                break;
        }
    }
}
