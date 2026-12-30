using System.Security.Cryptography;
using System.Text;
using Wallpaperer.Models;
using Wallpaperer.Services;

namespace Wallpaperer.Watcher;

/// <summary>A monitor as the background watcher sees it. HardwareId is null when unknown.</summary>
public sealed record WatchedMonitor(string Connector, string? HardwareId, int X, int Y, int Width, int Height)
{
    public MonitorDevice ToDevice() => new(Connector, Connector, X, Y, Width, Height, 1, false, Width, Height);
}

/// <summary>One monitor of a saved setup and the part of the saved image it showed.</summary>
public sealed record SavedMonitor(WatchedMonitor Monitor, int Left, int Top, int Width, int Height);

public sealed record SavedSetup(string Id, string AppliedPath, string ImageFile, IReadOnlyList<SavedMonitor> Monitors);

public sealed record LayoutPlan(SavedSetup Setup, bool IsOriginal, IReadOnlyDictionary<string, SavedMonitor> Matches);

public static class LayoutMatching
{
    private const int Tolerance = 2;

    /// <summary>Pairs present monitors with saved ones: unique hardware ids first, then connector names.</summary>
    public static Dictionary<string, SavedMonitor> Match(IReadOnlyList<SavedMonitor> saved, IReadOnlyList<WatchedMonitor> present)
    {
        var matches = new Dictionary<string, SavedMonitor>(StringComparer.Ordinal);
        var remaining = saved.ToList();
        var savedIds = UniqueIds(saved.Select(item => item.Monitor));
        var presentIds = UniqueIds(present);

        foreach (var monitor in present)
        {
            if (monitor.HardwareId is not { } id || !presentIds.Contains(id) || !savedIds.Contains(id))
                continue;
            var found = remaining.First(item => item.Monitor.HardwareId == id);
            matches[monitor.Connector] = found;
            remaining.Remove(found);
        }

        foreach (var monitor in present)
        {
            if (matches.ContainsKey(monitor.Connector))
                continue;
            var found = remaining.FirstOrDefault(item => item.Monitor.Connector == monitor.Connector);
            if (found is null)
                continue;

            var presentKnown = monitor.HardwareId is { } a && presentIds.Contains(a);
            var savedKnown = found.Monitor.HardwareId is { } b && savedIds.Contains(b);
            // Two different, trustworthy ids on one connector are two different monitors.
            if (presentKnown && savedKnown && monitor.HardwareId != found.Monitor.HardwareId)
                continue;

            matches[monitor.Connector] = found;
            remaining.Remove(found);
        }

        return matches;
    }

    private static HashSet<string> UniqueIds(IEnumerable<WatchedMonitor> monitors) =>
        monitors.Where(m => !string.IsNullOrEmpty(m.HardwareId))
            .GroupBy(m => m.HardwareId!, StringComparer.Ordinal)
            .Where(g => g.Count() == 1)
            .Select(g => g.Key)
            .ToHashSet(StringComparer.Ordinal);

    public static bool SameMonitors(SavedSetup setup, IReadOnlyList<WatchedMonitor> present) =>
        setup.Monitors.Count == present.Count && Match(setup.Monitors, present).Count == present.Count;

    /// <summary>Chooses what to show. Setups are ordered oldest first.</summary>
    public static LayoutPlan? Choose(IReadOnlyList<SavedSetup> setups, IReadOnlyList<WatchedMonitor> present)
    {
        if (present.Count == 0)
            return null;

        LayoutPlan? best = null;
        var bestScore = (0, 0);
        for (var i = 0; i < setups.Count; i++)
        {
            var setup = setups[i];
            var matches = Match(setup.Monitors, present);
            if (matches.Count == 0)
                continue;
            if (setups.Skip(i + 1).Any(newer => SupersedesTwins(setup, newer)))
                continue;

            var sameSet = matches.Count == present.Count && matches.Count == setup.Monitors.Count;
            var score = (matches.Count, sameSet ? 1 : 0);
            if (score.CompareTo(bestScore) < 0)
                continue;

            bestScore = score;
            best = new LayoutPlan(setup, sameSet && SameGeometry(matches, present), matches);
        }

        return best;
    }

    /// <summary>
    /// Whether a newer setup covers every monitor of an older one once identical
    /// monitors are treated as interchangeable. Their shared id and renamed
    /// connectors keep <see cref="Match"/> from seeing that.
    /// </summary>
    private static bool SupersedesTwins(SavedSetup older, SavedSetup newer)
    {
        var present = newer.Monitors.Select(m => m.Monitor).ToList();
        var twins = present.Concat(older.Monitors.Select(m => m.Monitor))
            .Where(m => !string.IsNullOrEmpty(m.HardwareId))
            .Select(m => m.HardwareId!)
            .Where(id => present.Count(m => m.HardwareId == id) > 1 || older.Monitors.Count(m => m.Monitor.HardwareId == id) > 1)
            .ToHashSet(StringComparer.Ordinal);
        if (twins.Count == 0)
            return false;

        var matches = Match(older.Monitors, present);
        if (matches.Count == older.Monitors.Count)
            return false;
        var free = present.Where(m => !matches.ContainsKey(m.Connector)).ToList();
        foreach (var left in older.Monitors.Where(m => !matches.ContainsValue(m)))
        {
            var id = left.Monitor.HardwareId;
            var index = id is not null && twins.Contains(id) ? free.FindIndex(m => m.HardwareId == id) : -1;
            if (index < 0)
                return false;
            free.RemoveAt(index);
        }

        return true;
    }

    private static bool SameGeometry(Dictionary<string, SavedMonitor> matches, IReadOnlyList<WatchedMonitor> present)
    {
        var minX = present.Min(m => m.X);
        var minY = present.Min(m => m.Y);
        var savedX = matches.Values.Min(s => s.Monitor.X);
        var savedY = matches.Values.Min(s => s.Monitor.Y);
        return present.All(m =>
        {
            var s = matches[m.Connector].Monitor;
            return Math.Abs(m.X - minX - (s.X - savedX)) <= Tolerance
                && Math.Abs(m.Y - minY - (s.Y - savedY)) <= Tolerance
                && Math.Abs(m.Width - s.Width) <= Tolerance
                && Math.Abs(m.Height - s.Height) <= Tolerance;
        });
    }

    public static string Fingerprint(IReadOnlyList<WatchedMonitor> monitors, string prefix = "")
    {
        if (monitors.Count == 0)
            return "";
        var minX = monitors.Min(m => m.X);
        var minY = monitors.Min(m => m.Y);
        var text = prefix + "|" + string.Join(";", monitors
            .Select(m => $"{m.Connector},{m.HardwareId},{m.X - minX},{m.Y - minY},{m.Width},{m.Height}")
            .Order(StringComparer.Ordinal));
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)))[..16].ToLowerInvariant();
    }

    /// <summary>
    /// Links the monitors the window drew with the watcher's view of the same desk.
    /// The two can use different scales, so positions are compared relative to the whole desk.
    /// </summary>
    public static List<SavedMonitor>? Pair(IReadOnlyList<MonitorDevice> drawn, IReadOnlyList<WatchedMonitor> watched)
    {
        if (drawn.Count == 0 || drawn.Count != watched.Count)
            return null;

        var canvas = SpanLayout.Measure(drawn);
        var other = SpanLayout.Measure(watched.Select(m => m.ToDevice()).ToList());
        if (canvas.Width <= 0 || canvas.Height <= 0 || other.Width <= 0 || other.Height <= 0)
            return null;

        var candidates = new List<(double Distance, int Drawn, int Watched)>();
        for (var i = 0; i < drawn.Count; i++)
        {
            var (ax, ay) = Center(canvas, canvas.Rectangles[i]);
            for (var j = 0; j < watched.Count; j++)
            {
                var (bx, by) = Center(other, other.Rectangles[j]);
                candidates.Add(((ax - bx) * (ax - bx) + (ay - by) * (ay - by), i, j));
            }
        }

        var result = new SavedMonitor?[drawn.Count];
        var used = new bool[watched.Count];
        foreach (var (_, i, j) in candidates.OrderBy(c => c.Distance))
        {
            if (result[i] is not null || used[j])
                continue;
            var r = canvas.Rectangles[i];
            result[i] = new SavedMonitor(watched[j], r.Left, r.Top, r.Width, r.Height);
            used[j] = true;
        }

        return result.Select(item => item!).ToList();
    }

    private static (double, double) Center(SpanCanvas canvas, DestinationRect r) =>
        ((r.Left + r.Right) / 2.0 / canvas.Width, (r.Top + r.Bottom) / 2.0 / canvas.Height);
}
