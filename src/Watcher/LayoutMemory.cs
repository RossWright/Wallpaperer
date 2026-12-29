using System.Diagnostics;
using Wallpaperer.Models;

namespace Wallpaperer.Watcher;

/// <summary>The window's side of the watcher.</summary>
public interface ILayoutMemory
{
    Task RememberAsync(IReadOnlyList<MonitorDevice> drawn, string appliedPath);

    /// <summary>Lets a running watcher settle the wallpaper for the new layout.</summary>
    Task SyncAsync();
}

public sealed class LayoutMemory(LayoutStore store, IWatchedMonitors monitors, Action<string>? ensureRunning = null) : ILayoutMemory
{
    public static LayoutMemory CreateDefault() => new(new LayoutStore(LayoutStore.DefaultDirectory()), WatcherHost.CreateMonitors());

    public async Task RememberAsync(IReadOnlyList<MonitorDevice> drawn, string appliedPath)
    {
        try
        {
            var watched = await monitors.ReadAsync(CancellationToken.None);
            if (LayoutMatching.Pair(drawn, watched) is not { } paired)
                return;
            await Task.Run(() => store.RecordAsync(appliedPath, paired, CancellationToken.None));
            if (store.HasMultiMonitorSetup())
                (ensureRunning ?? WatcherLauncher.EnsureRunning)(store.Directory);
        }
        catch (Exception exception)
        {
            // The wallpaper itself was applied; remembering it is best effort.
            Trace.WriteLine("Could not remember the layout: " + exception.Message);
        }
    }

    public Task SyncAsync() =>
        LocalChannel.SendAsync(store.Directory, WatcherLauncher.WatcherRole, "sync", TimeSpan.FromSeconds(20));
}
