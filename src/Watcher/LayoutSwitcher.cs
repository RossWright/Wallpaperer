using SkiaSharp;
using Wallpaperer.Services;

namespace Wallpaperer.Watcher;

public interface IWatchedMonitors
{
    /// <summary>Returns the connected monitors, or an empty list when none can be read.</summary>
    Task<IReadOnlyList<WatchedMonitor>> ReadAsync(CancellationToken cancellationToken);
}

/// <summary>Puts the wallpaper that fits the present monitors on the desktop.</summary>
public sealed class LayoutSwitcher(LayoutStore store, IWallpaperApplier applier, ICurrentWallpaperSource current)
{
    /// <returns>The path applied, or null when nothing changed.</returns>
    public async Task<string?> ApplyAsync(IReadOnlyList<WatchedMonitor> present, CancellationToken cancellationToken)
    {
        if (present.Count == 0)
            return null;

        using var _ = await store.LockAsync(cancellationToken);
        var state = store.Load();
        var plan = LayoutMatching.Choose(state.Setups, present);
        if (plan is null)
            return null;

        var showing = (await current.ReadAsync(cancellationToken)).Desktop.Path;
        // Leave alone a wallpaper the user chose outside Wallpaperer.
        if (!store.Manages(state, showing))
            return null;

        var copy = store.PathOf(plan.Setup.ImageFile);
        string target;
        if (plan.IsOriginal)
        {
            if (Same(showing, copy))
                return null;
            target = File.Exists(plan.Setup.AppliedPath) ? plan.Setup.AppliedPath : copy;
        }
        else
        {
            target = store.PathOf($"layout-{LayoutMatching.Fingerprint(present, plan.Setup.Id)}.jpg");
            if (!File.Exists(target))
                Render(copy, target, present, plan);
        }

        if (Same(showing, target))
            return null;

        await applier.ApplyAsync(target, cancellationToken);
        store.Prune(state, keep: target);
        return target;
    }

    private static bool Same(string? a, string b) =>
        a is not null && string.Equals(Path.GetFullPath(a), b,
            OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);

    internal static void Render(string source, string target, IReadOnlyList<WatchedMonitor> present, LayoutPlan plan)
    {
        var canvas = SpanLayout.Measure(present.Select(m => m.ToDevice()).ToList());
        using var image = SKBitmap.Decode(source) ?? throw new WallpaperComposeException($"Could not read {source}.");
        using var output = new SKBitmap(new SKImageInfo(canvas.Width, canvas.Height, SKColorType.Rgba8888, SKAlphaType.Opaque));
        using (var drawing = new SKCanvas(output))
        using (var picture = SKImage.FromBitmap(image))
        {
            drawing.Clear(SKColors.Black);
            var sampling = new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear);
            foreach (var rect in canvas.Rectangles)
            {
                if (!plan.Matches.TryGetValue(rect.Connector, out var saved) || saved.Width <= 0 || saved.Height <= 0)
                    continue;

                // Cover the monitor, cropping the saved slice evenly if its shape changed.
                var cover = SpanLayout.Cover(saved.Width, saved.Height, 0, 0, rect.Width, rect.Height);
                var insetX = -cover.X / cover.Scale;
                var insetY = -cover.Y / cover.Scale;
                var from = new SKRect(saved.Left + insetX, saved.Top + insetY,
                    saved.Left + saved.Width - insetX, saved.Top + saved.Height - insetY);
                drawing.DrawImage(picture, from, new SKRect(rect.Left, rect.Top, rect.Right, rect.Bottom), sampling);
            }
        }

        using var encoded = SKImage.FromBitmap(output);
        using var data = encoded.Encode(SKEncodedImageFormat.Jpeg, 92)
            ?? throw new WallpaperComposeException("Could not encode the wallpaper.");
        var temp = target + ".tmp";
        using (var stream = File.Create(temp))
            data.SaveTo(stream);
        File.Move(temp, target, overwrite: true);
    }
}
