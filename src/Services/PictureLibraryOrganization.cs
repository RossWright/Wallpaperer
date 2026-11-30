using System.Numerics;
using System.Text.Json.Serialization;

namespace Wallpaperer.Services;

public sealed record LibraryPin(
    [property: JsonPropertyName("kind")] string Kind,
    [property: JsonPropertyName("path")] string Path)
{
    public const string Image = "image";
    public const string Folder = "folder";
}

public sealed record PictureArrangementResult(IReadOnlyList<string> Paths, int HiddenCount);

public readonly record struct DuplicateCandidate(
    string Path,
    int Width,
    int Height,
    long Length,
    string? ContentHash,
    ulong? VisualHash,
    DateTime ModifiedUtc = default);

public readonly record struct DuplicateChoice(string Keep, IReadOnlyList<string> Discard);

public static class PictureLibraryOrganization
{
    public static string Normalize(string path)
    {
        var full = Path.GetFullPath(path);
        return full.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
    }

    public static string FolderOf(string path)
    {
        var directory = Path.GetDirectoryName(Normalize(path));
        return string.IsNullOrEmpty(directory) ? "" : Normalize(directory);
    }

    public static bool IsHidden(
        string path,
        IReadOnlyList<string> hiddenImages,
        IReadOnlyList<string> hiddenFolders,
        IReadOnlyList<string> shownImages)
    {
        var key = Normalize(path);
        if (hiddenImages.Any(item => Normalize(item) == key))
            return true;
        if (shownImages.Any(item => Normalize(item) == key))
            return false;

        return IsCoveredByHiddenFolder(path, hiddenFolders);
    }

    public static bool IsCoveredByHiddenFolder(string path, IEnumerable<string> hiddenFolders)
    {
        var hidden = hiddenFolders.Select(Normalize).ToHashSet(StringComparer.Ordinal);
        var folder = FolderOf(path);
        while (!string.IsNullOrEmpty(folder))
        {
            if (hidden.Contains(folder))
                return true;

            var parent = Path.GetDirectoryName(folder);
            if (string.IsNullOrEmpty(parent))
                break;

            parent = Normalize(parent);
            if (string.IsNullOrEmpty(parent) || parent == folder)
                break;

            folder = parent;
        }

        return false;
    }

    public static IReadOnlyList<string> AncestorFolders(string imagePath)
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var homeKey = string.IsNullOrEmpty(home) ? null : Normalize(home);
        var folders = new List<string>();
        var folder = FolderOf(imagePath);
        while (!string.IsNullOrEmpty(folder))
        {
            folders.Add(folder);
            if (homeKey is not null && folder == homeKey)
                break;

            var parent = Path.GetDirectoryName(folder);
            if (string.IsNullOrEmpty(parent))
                break;

            parent = Normalize(parent);
            if (string.IsNullOrEmpty(parent) || parent == folder)
                break;

            folder = parent;
        }

        return folders;
    }

    public static IReadOnlyList<string> HiddenAncestors(string imagePath, IEnumerable<string> hiddenFolders)
    {
        var hidden = hiddenFolders.Select(Normalize).ToHashSet(StringComparer.Ordinal);
        return AncestorFolders(imagePath).Where(hidden.Contains).ToList();
    }

    public static string ShortenFolderLabel(string displayPath, Func<string, bool> fits)
    {
        if (string.IsNullOrEmpty(displayPath) || fits(displayPath))
            return displayPath;

        var parts = displayPath.Split(['/', '\\'], StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0)
            return displayPath;

        for (var drop = 1; drop < parts.Length; drop++)
        {
            var candidate = ".../" + string.Join('/', parts[drop..]);
            if (fits(candidate))
                return candidate;
        }

        var leaf = parts[^1];
        var stem = parts.Length > 1 ? ".../" : "";
        for (var length = leaf.Length - 1; length >= 1; length--)
        {
            var candidate = stem + leaf[..length] + "...";
            if (fits(candidate))
                return candidate;
        }

        return stem.Length > 0 ? ".../" : "...";
    }

    public static string DisplayFolder(string folder)
    {
        var normalized = Normalize(folder);
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (!string.IsNullOrEmpty(home))
        {
            var homeKey = Normalize(home);
            if (normalized == homeKey)
                return Path.GetFileName(homeKey);
            if (normalized.StartsWith(homeKey + Path.DirectorySeparatorChar, StringComparison.Ordinal))
                return Path.GetRelativePath(homeKey, normalized);
        }

        return normalized;
    }

    public static IReadOnlyList<string> HideDuplicateCopies(IReadOnlyList<DuplicateCandidate> ordered, bool keepNewest = false)
    {
        var clusters = Cluster(ordered);
        var best = Winners(ordered, clusters, keepNewest);
        var drop = new HashSet<int>();
        for (var index = 0; index < ordered.Count; index++)
        {
            var root = clusters.Find(index);
            if (clusters.Size(root) > 1 && best[root] != index)
                drop.Add(index);
        }

        if (drop.Count == 0)
            return ordered.Select(picture => picture.Path).ToArray();

        var kept = new List<string>(ordered.Count - drop.Count);
        for (var index = 0; index < ordered.Count; index++)
        {
            if (!drop.Contains(index))
                kept.Add(ordered[index].Path);
        }

        return kept;
    }

    public static DuplicateChoice ChooseDuplicate(IReadOnlyList<DuplicateCandidate> ordered, string focus, bool keepNewest = false)
    {
        var focusIndex = -1;
        for (var index = 0; index < ordered.Count; index++)
        {
            if (ordered[index].Path == focus)
            {
                focusIndex = index;
                break;
            }
        }

        if (focusIndex < 0)
            return new DuplicateChoice(focus, []);

        var clusters = Cluster(ordered);
        var best = Winners(ordered, clusters, keepNewest);
        var root = clusters.Find(focusIndex);
        var keep = best[root];
        var discard = new List<string>();
        for (var index = 0; index < ordered.Count; index++)
        {
            if (clusters.Find(index) == root && index != keep)
                discard.Add(ordered[index].Path);
        }

        return new DuplicateChoice(ordered[keep].Path, discard);
    }

    private static Dictionary<int, int> Winners(IReadOnlyList<DuplicateCandidate> ordered, Clusters clusters, bool keepNewest)
    {
        var best = new Dictionary<int, int>();
        for (var index = 0; index < ordered.Count; index++)
        {
            var root = clusters.Find(index);
            if (!best.TryGetValue(root, out var chosen) || Prefer(ordered[index], index, ordered[chosen], chosen, keepNewest))
                best[root] = index;
        }

        return best;
    }

    private static bool Prefer(
        DuplicateCandidate picture,
        int index,
        DuplicateCandidate current,
        int currentIndex,
        bool keepNewest)
    {
        if (keepNewest && picture.ModifiedUtc != current.ModifiedUtc)
            return picture.ModifiedUtc > current.ModifiedUtc;

        if (picture.Length != current.Length)
            return picture.Length > current.Length;

        return index < currentIndex;
    }

    private static Clusters Cluster(IReadOnlyList<DuplicateCandidate> ordered)
    {
        var clusters = new Clusters(ordered.Count);
        var byContent = new Dictionary<(int Width, int Height, string Hash), int>();
        var byVisual = new Dictionary<(int Width, int Height, ulong Hash), int>();
        for (var index = 0; index < ordered.Count; index++)
        {
            var picture = ordered[index];
            if (picture.Width <= 0 || picture.Height <= 0)
                continue;

            if (!string.IsNullOrEmpty(picture.ContentHash))
            {
                var key = (picture.Width, picture.Height, picture.ContentHash);
                if (byContent.TryGetValue(key, out var previous))
                    clusters.Union(previous, index);
                else
                    byContent[key] = index;
            }

            if (picture.VisualHash is not ulong visual)
                continue;

            var exact = (picture.Width, picture.Height, visual);
            if (byVisual.TryGetValue(exact, out var same))
                clusters.Union(same, index);
            else
                byVisual[exact] = index;

            for (var bit = 0; bit < 64; bit++)
            {
                var neighbor = visual ^ (1ul << bit);
                if (byVisual.TryGetValue((picture.Width, picture.Height, neighbor), out var near))
                    clusters.Union(near, index);
            }
        }

        return clusters;
    }

    private sealed class Clusters(int count)
    {
        private readonly int[] _parent = Enumerable.Range(0, count).ToArray();
        private readonly int[] _size = Enumerable.Repeat(1, count).ToArray();

        public int Find(int index)
        {
            while (_parent[index] != index)
            {
                _parent[index] = _parent[_parent[index]];
                index = _parent[index];
            }

            return index;
        }

        public int Size(int root) => _size[Find(root)];

        public void Union(int left, int right)
        {
            left = Find(left);
            right = Find(right);
            if (left == right)
                return;

            if (_size[left] < _size[right])
                (left, right) = (right, left);

            _parent[right] = left;
            _size[left] += _size[right];
        }
    }

    public static PictureArrangementResult Arrange(
        IReadOnlyList<string> newestFirst,
        IReadOnlyList<LibraryPin> pins,
        IReadOnlyList<string> hiddenImages,
        IReadOnlyList<string> hiddenFolders,
        IReadOnlyList<string> shownImages,
        bool showHidden,
        IReadOnlySet<string>? alwaysFirst = null)
    {
        var byPath = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var path in newestFirst)
            byPath.TryAdd(Normalize(path), path);

        var visibility = new PictureVisibility(hiddenImages, hiddenFolders, shownImages);
        bool IsAlwaysFirst(string path) => alwaysFirst is not null && alwaysFirst.Contains(Normalize(path));
        bool IsPictureHidden(string path) => !IsAlwaysFirst(path) && visibility.IsHidden(path);

        var seen = new HashSet<string>(StringComparer.Ordinal);
        var main = new List<string>();

        void Take(string path)
        {
            var key = Normalize(path);
            if (!byPath.ContainsKey(key) || IsPictureHidden(path) || !seen.Add(key))
                return;

            main.Add(byPath[key]);
        }

        foreach (var path in newestFirst)
        {
            if (IsAlwaysFirst(path))
                Take(path);
        }

        foreach (var pin in pins)
        {
            if (pin.Kind == LibraryPin.Image)
            {
                Take(pin.Path);
                continue;
            }

            if (pin.Kind != LibraryPin.Folder)
                continue;

            var folder = Normalize(pin.Path);
            foreach (var path in newestFirst)
            {
                if (FolderOf(path) == folder)
                    Take(path);
            }
        }

        foreach (var path in newestFirst)
            Take(path);

        var hidden = newestFirst.Where(IsPictureHidden).ToList();
        if (!showHidden)
            return new PictureArrangementResult(main, hidden.Count);

        var ordered = new List<string>(main.Count + hidden.Count);
        ordered.AddRange(main);
        ordered.AddRange(hidden);
        return new PictureArrangementResult(ordered, hidden.Count);
    }

    public static void MoveImageToTop(
        List<LibraryPin> pins,
        List<string> hiddenImages,
        List<string> hiddenFolders,
        List<string> shownImages,
        string path)
    {
        var image = Normalize(path);
        pins.RemoveAll(pin => pin.Kind == LibraryPin.Image && Normalize(pin.Path) == image);
        pins.Insert(0, new LibraryPin(LibraryPin.Image, image));
        hiddenImages.RemoveAll(item => Normalize(item) == image);
        if (IsCoveredByHiddenFolder(image, hiddenFolders))
            AddDistinct(shownImages, image);
        else
            shownImages.RemoveAll(item => Normalize(item) == image);
    }

    public static void MoveFolderToTop(
        List<LibraryPin> pins,
        List<string> hiddenImages,
        List<string> hiddenFolders,
        List<string> shownImages,
        string path,
        IEnumerable<string> knownPaths) =>
        PinFolder(pins, hiddenImages, hiddenFolders, shownImages, FolderOf(path), knownPaths);

    public static void PinFolder(
        List<LibraryPin> pins,
        List<string> hiddenImages,
        List<string> hiddenFolders,
        List<string> shownImages,
        string folder,
        IEnumerable<string> knownPaths)
    {
        var chosen = Normalize(folder);
        pins.RemoveAll(pin =>
            (pin.Kind == LibraryPin.Folder && Normalize(pin.Path) == chosen)
            || (pin.Kind == LibraryPin.Image && FolderOf(pin.Path) == chosen));
        pins.Insert(0, new LibraryPin(LibraryPin.Folder, chosen));
        hiddenFolders.RemoveAll(item => Normalize(item) == chosen);
        hiddenImages.RemoveAll(item => FolderOf(item) == chosen);
        if (IsCoveredByHiddenFolder(Path.Combine(chosen, "picture"), hiddenFolders))
        {
            foreach (var other in knownPaths.Where(item => FolderOf(item) == chosen))
                AddDistinct(shownImages, Normalize(other));
        }
        else
        {
            shownImages.RemoveAll(item => FolderOf(item) == chosen);
        }
    }

    public static void HideImage(List<LibraryPin> pins, List<string> hiddenImages, List<string> shownImages, string path)
    {
        var image = Normalize(path);
        AddDistinct(hiddenImages, image);
        shownImages.RemoveAll(item => Normalize(item) == image);
        pins.RemoveAll(pin => pin.Kind == LibraryPin.Image && Normalize(pin.Path) == image);
    }

    public static void HideFolder(
        List<LibraryPin> pins,
        List<string> hiddenImages,
        List<string> hiddenFolders,
        List<string> shownImages,
        string folder)
    {
        var normalized = Normalize(folder);
        AddDistinct(hiddenFolders, normalized);
        RemoveNestedHiddenFolders(hiddenFolders);
        pins.RemoveAll(pin => IsInside(pin.Kind == LibraryPin.Folder ? pin.Path : FolderOf(pin.Path), normalized));
        hiddenImages.RemoveAll(item => IsInside(FolderOf(item), normalized));
        shownImages.RemoveAll(item => IsInside(FolderOf(item), normalized));
    }

    public static void ShowImage(
        List<string> hiddenImages,
        List<string> hiddenFolders,
        List<string> shownImages,
        string path)
    {
        var image = Normalize(path);
        hiddenImages.RemoveAll(item => Normalize(item) == image);
        if (IsCoveredByHiddenFolder(image, hiddenFolders))
            AddDistinct(shownImages, image);
        else
            shownImages.RemoveAll(item => Normalize(item) == image);
    }

    public static void ShowFolder(List<string> hiddenFolders, string folder) =>
        hiddenFolders.RemoveAll(item => Normalize(item) == Normalize(folder));

    public static void RemoveNestedHiddenFolders(List<string> hiddenFolders)
    {
        var normalized = hiddenFolders.Select(Normalize).Distinct(StringComparer.Ordinal).ToList();
        var kept = normalized
            .Where(folder => !normalized.Any(other => other != folder && IsInside(folder, other)))
            .ToList();
        hiddenFolders.Clear();
        hiddenFolders.AddRange(kept);
    }

    private static bool IsInside(string path, string folder)
    {
        var normalized = Normalize(path);
        return normalized == folder
            || normalized.StartsWith(folder + Path.DirectorySeparatorChar, StringComparison.Ordinal);
    }

    private static void AddDistinct(List<string> paths, string path)
    {
        if (paths.All(item => Normalize(item) != path))
            paths.Add(path);
    }
}

public sealed class PictureVisibility
{
    private readonly HashSet<string> _hiddenImages;
    private readonly HashSet<string> _shownImages;
    private readonly HashSet<string> _hiddenFolders;

    public PictureVisibility(
        IReadOnlyList<string> hiddenImages,
        IReadOnlyList<string> hiddenFolders,
        IReadOnlyList<string> shownImages)
    {
        _hiddenImages = hiddenImages.Select(PictureLibraryOrganization.Normalize).ToHashSet(StringComparer.Ordinal);
        _shownImages = shownImages.Select(PictureLibraryOrganization.Normalize).ToHashSet(StringComparer.Ordinal);
        _hiddenFolders = hiddenFolders.Select(PictureLibraryOrganization.Normalize).ToHashSet(StringComparer.Ordinal);
    }

    public bool IsHidden(string path)
    {
        var key = PictureLibraryOrganization.Normalize(path);
        if (_hiddenImages.Contains(key))
            return true;
        if (_shownImages.Contains(key))
            return false;

        var folder = PictureLibraryOrganization.FolderOf(key);
        while (!string.IsNullOrEmpty(folder))
        {
            if (_hiddenFolders.Contains(folder))
                return true;

            var parent = Path.GetDirectoryName(folder);
            if (string.IsNullOrEmpty(parent))
                break;

            parent = PictureLibraryOrganization.Normalize(parent);
            if (string.IsNullOrEmpty(parent) || parent == folder)
                break;

            folder = parent;
        }

        return false;
    }
}
