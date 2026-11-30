using System.Security.Cryptography;
using SkiaSharp;
using Wallpaperer.Models;

namespace Wallpaperer.Services;

public static class WallpaperHistory
{
    public readonly record struct WallpaperCommit(string Path, IReadOnlyList<string> Replace, PictureRecord Record);

    public static bool IsSavedWallpaper(string path, string directory)
    {
        if (string.IsNullOrWhiteSpace(path) || string.IsNullOrWhiteSpace(directory))
            return false;

        string fullDirectory;
        string fullPath;
        try
        {
            fullDirectory = Path.GetFullPath(directory);
            fullPath = Path.GetFullPath(path);
        }
        catch (Exception exception) when (exception is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return false;
        }

        var folder = Path.GetDirectoryName(fullPath);
        if (!string.Equals(folder, fullDirectory, StringComparison.Ordinal))
            return false;

        var name = Path.GetFileName(fullPath);
        return name.EndsWith(".jpg", StringComparison.OrdinalIgnoreCase)
            && (name.StartsWith("wallpaperer-", StringComparison.Ordinal) || name.StartsWith("span-", StringComparison.Ordinal));
    }

    public static List<PictureRecord> Include(IReadOnlyList<PictureRecord> pictures, string directory)
    {
        var byPath = new Dictionary<string, PictureRecord>(StringComparer.Ordinal);
        foreach (var picture in pictures)
        {
            var full = FullPath(picture.Path);
            if (full is null)
                continue;
            if (IsSavedWallpaper(full, directory) && !File.Exists(full))
                continue;

            byPath[full] = picture with { Path = full };
        }

        if (Directory.Exists(directory))
        {
            foreach (var path in Enumerate(directory))
            {
                var full = Path.GetFullPath(path);
                byPath.TryGetValue(full, out var previous);
                var info = new FileInfo(full);
                if (previous is not null
                    && previous.Length == info.Length
                    && previous.LastWriteTimeUtc == info.LastWriteTimeUtc
                    && !string.IsNullOrEmpty(previous.ContentHash)
                    && !string.IsNullOrEmpty(previous.VisualHash))
                    continue;

                byPath[full] = Read(full, previous);
            }
        }

        var merged = byPath.Values.ToList();
        merged.Sort(static (left, right) => PictureRecord.CompareNewest(left, right));
        return merged;
    }

    public static PictureRecord Read(string path, PictureRecord? previous)
    {
        var info = new FileInfo(path);
        var pixels = ImageDimensions.TryRead(path);
        var modified = info.LastWriteTimeUtc;
        var hash = ImageHash.Reuse(previous, info.Length, modified) ?? ImageHash.TryCompute(path);
        var visual = previous is not null
            && previous.Length == info.Length
            && previous.LastWriteTimeUtc == modified
            && !string.IsNullOrEmpty(previous.VisualHash)
            ? previous.VisualHash
            : ImageVisualHash.FromFile(path);
        return new PictureRecord(path, modified, pixels?.Width, pixels?.Height, info.Length, hash, visual);
    }

    public static WallpaperCommit Prepare(SKBitmap bitmap, string directory, DateTimeOffset? timestamp = null)
    {
        Directory.CreateDirectory(directory);
        var encoded = Encode(bitmap);
        var content = Convert.ToHexString(SHA256.HashData(encoded));
        var visual = Parse(ImageVisualHash.FromBitmap(bitmap));
        var existing = SameSize(directory, bitmap.Width, bitmap.Height);
        const string incoming = "\0";
        var candidates = new List<DuplicateCandidate>(existing.Count + 1);
        foreach (var saved in existing)
        {
            candidates.Add(new DuplicateCandidate(
                saved.Path,
                saved.Width,
                saved.Height,
                saved.Length,
                saved.ContentHash,
                saved.VisualHash,
                saved.ModifiedUtc));
        }

        candidates.Add(new DuplicateCandidate(incoming, bitmap.Width, bitmap.Height, encoded.Length, content, visual, DateTime.MinValue));
        var choice = PictureLibraryOrganization.ChooseDuplicate(candidates, incoming, keepNewest: true);
        if (choice.Keep == incoming)
        {
            var path = Write(directory, encoded, timestamp);
            var written = new FileInfo(path);
            var record = new PictureRecord(path, written.LastWriteTimeUtc, bitmap.Width, bitmap.Height, written.Length, content, Format(visual));
            return new WallpaperCommit(path, [], record);
        }

        var keep = existing.First(saved => saved.Path == choice.Keep);
        var replace = choice.Discard.Where(path => path != incoming).ToArray();
        var kept = new PictureRecord(keep.Path, keep.ModifiedUtc, keep.Width, keep.Height, keep.Length, keep.ContentHash, Format(keep.VisualHash));
        return new WallpaperCommit(keep.Path, replace, kept);
    }

    public static void Commit(IReadOnlyList<string> replace)
    {
        foreach (var path in replace)
        {
            try
            {
                if (File.Exists(path))
                    File.Delete(path);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
            }
        }
    }

    private static List<SavedWallpaper> SameSize(string directory, int width, int height)
    {
        var saved = new List<SavedWallpaper>();
        if (!Directory.Exists(directory))
            return saved;

        foreach (var path in Enumerate(directory))
        {
            var full = Path.GetFullPath(path);
            var pixels = ImageDimensions.TryRead(full);
            if (pixels is not { } size || size.Width != width || size.Height != height)
                continue;

            var info = new FileInfo(full);
            saved.Add(new SavedWallpaper(
                full,
                size.Width,
                size.Height,
                info.Length,
                info.LastWriteTimeUtc,
                ImageHash.TryCompute(full),
                Parse(ImageVisualHash.FromFile(full))));
        }

        return saved;
    }

    private static byte[] Encode(SKBitmap bitmap)
    {
        using var image = SKImage.FromBitmap(bitmap);
        using var data = image.Encode(SKEncodedImageFormat.Jpeg, 92)
            ?? throw new WallpaperComposeException("Could not encode the wallpaper.");
        return data.ToArray();
    }

    private static string Write(string directory, byte[] encoded, DateTimeOffset? timestamp)
    {
        var stamp = (timestamp ?? DateTimeOffset.Now).DateTime;
        var path = Path.Combine(directory, $"wallpaperer-{stamp:yyyyMMddHHmmss}.jpg");
        var suffix = 2;
        while (File.Exists(path))
        {
            path = Path.Combine(directory, $"wallpaperer-{stamp:yyyyMMddHHmmss}-{suffix}.jpg");
            suffix++;
        }

        File.WriteAllBytes(path, encoded);
        return Path.GetFullPath(path);
    }

    private static IEnumerable<string> Enumerate(string directory)
    {
        foreach (var path in Directory.EnumerateFiles(directory, "wallpaperer-*.jpg"))
            yield return path;
        foreach (var path in Directory.EnumerateFiles(directory, "span-*.jpg"))
            yield return path;
    }

    private static ulong? Parse(string? hash)
    {
        if (string.IsNullOrEmpty(hash))
            return null;

        return ulong.TryParse(hash, System.Globalization.NumberStyles.HexNumber, System.Globalization.CultureInfo.InvariantCulture, out var bits)
            ? bits
            : null;
    }

    private static string? Format(ulong? hash) => hash?.ToString("X16");

    private static string? FullPath(string path)
    {
        try
        {
            return Path.GetFullPath(path);
        }
        catch (Exception exception) when (exception is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return null;
        }
    }

    private readonly record struct SavedWallpaper(
        string Path,
        int Width,
        int Height,
        long Length,
        DateTime ModifiedUtc,
        string? ContentHash,
        ulong? VisualHash);
}
