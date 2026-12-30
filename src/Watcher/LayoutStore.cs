using System.Text.Json;

namespace Wallpaperer.Watcher;

/// <summary>Remembers applied wallpapers per monitor layout. Shared by the window and the watcher.</summary>
public sealed class LayoutStore(string directory)
{
    public const int MaxSetups = 6;
    private const int MaxRememberedPaths = 20;
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    public string Directory { get; } = Path.GetFullPath(directory);

    private string StatePath => Path.Combine(Directory, "layouts.json");

    public static string DefaultDirectory() => ChooseDirectory(
        OperatingSystem.IsWindows(),
        Environment.GetEnvironmentVariable("SNAP_USER_COMMON"),
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData));

    /// <summary>
    /// Windows uses roaming AppData because Velopack wipes %LocalAppData%\Wallpaperer on reinstall.
    /// The snap uses its common folder because the per-revision folder goes away after updates.
    /// </summary>
    public static string ChooseDirectory(bool windows, string? snapCommon, string roaming, string local)
    {
        if (windows)
            return Path.Combine(roaming, "Wallpaperer", "layouts");
        if (!string.IsNullOrWhiteSpace(snapCommon))
            return Path.Combine(snapCommon, "layouts");
        return Path.Combine(local, "wallpaperer", "layouts");
    }

    public sealed class State
    {
        public List<SavedSetup> Setups { get; set; } = [];
        public List<string> AppliedPaths { get; set; } = [];
    }

    public State Load()
    {
        try
        {
            if (!File.Exists(StatePath))
                return new State();
            var state = JsonSerializer.Deserialize<State>(File.ReadAllText(StatePath), Json) ?? new State();
            state.Setups ??= [];
            state.AppliedPaths ??= [];
            state.Setups.RemoveAll(s => s?.Monitors is null || s.Monitors.Count == 0 || string.IsNullOrEmpty(s.ImageFile));
            return state;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException)
        {
            return new State();
        }
    }

    private string EnabledPath => PathOf("watcher-enabled");

    /// <summary>
    /// The user's choice to run the watcher. Kept here because an autostart entry
    /// can disappear on its own, for example during a repair reinstall.
    /// </summary>
    public bool WatcherEnabled => File.Exists(EnabledPath);

    public void SetWatcherEnabled(bool enabled)
    {
        if (enabled)
        {
            System.IO.Directory.CreateDirectory(Directory);
            File.WriteAllText(EnabledPath, "");
        }
        else if (File.Exists(EnabledPath))
        {
            File.Delete(EnabledPath);
        }
    }

    private string IconHiddenPath => PathOf("icon-hidden");

    /// <summary>Whether the watcher shows its tray or top-bar icon. On unless the user hid it.</summary>
    public bool TrayIconVisible => !File.Exists(IconHiddenPath);

    public void SetTrayIconVisible(bool visible)
    {
        if (visible)
        {
            if (File.Exists(IconHiddenPath))
                File.Delete(IconHiddenPath);
        }
        else
        {
            System.IO.Directory.CreateDirectory(Directory);
            File.WriteAllText(IconHiddenPath, "");
        }
    }

    public string PathOf(string file) => Path.Combine(Directory, file);

    public async Task<IDisposable> LockAsync(CancellationToken cancellationToken)
    {
        System.IO.Directory.CreateDirectory(Directory);
        var path = PathOf("layouts.lock");
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                return new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            }
            catch (IOException) when (attempt < 600)
            {
                await Task.Delay(100, cancellationToken);
            }
        }
    }

    public async Task<SavedSetup> RecordAsync(string appliedPath, IReadOnlyList<SavedMonitor> monitors, CancellationToken cancellationToken)
    {
        using var _ = await LockAsync(cancellationToken);
        var state = Load();
        var id = Guid.NewGuid().ToString("n")[..12];
        var file = $"setup-{id}.jpg";
        File.Copy(appliedPath, PathOf(file), overwrite: true);
        var setup = new SavedSetup(id, Path.GetFullPath(appliedPath), file, monitors);

        var present = monitors.Select(m => m.Monitor).ToList();
        // A newer setup replaces older ones that cover only monitors it also covers.
        state.Setups.RemoveAll(old => LayoutMatching.Match(old.Monitors, present).Count == old.Monitors.Count);
        state.Setups.Add(setup);
        while (state.Setups.Count > MaxSetups)
            state.Setups.RemoveAt(0);

        state.AppliedPaths.Remove(setup.AppliedPath);
        state.AppliedPaths.Add(setup.AppliedPath);
        if (state.AppliedPaths.Count > MaxRememberedPaths)
            state.AppliedPaths.RemoveRange(0, state.AppliedPaths.Count - MaxRememberedPaths);

        var temp = StatePath + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(state, Json));
        File.Move(temp, StatePath, overwrite: true);
        Prune(state, keep: null);
        return setup;
    }

    public bool Manages(State state, string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return false;
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        string full;
        try
        {
            full = Path.GetFullPath(path);
        }
        catch (Exception exception) when (exception is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return false;
        }

        return string.Equals(Path.GetDirectoryName(full), Directory, comparison)
            || state.AppliedPaths.Contains(full, StringComparer.FromComparison(comparison))
            || state.Setups.Any(s => string.Equals(s.AppliedPath, full, comparison));
    }

    /// <summary>Deletes images no saved setup needs. Derived images other than keep go too.</summary>
    public void Prune(State state, string? keep)
    {
        var live = state.Setups.Select(s => s.ImageFile).ToHashSet(StringComparer.Ordinal);
        if (keep is not null)
            live.Add(Path.GetFileName(keep));
        foreach (var path in System.IO.Directory.EnumerateFiles(Directory, "*.jpg"))
        {
            if (live.Contains(Path.GetFileName(path)))
                continue;
            try
            {
                File.Delete(path);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
            }
        }
    }
}
