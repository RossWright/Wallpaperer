using System.Security.Cryptography;
using System.Text;
using SkiaSharp;
using Wallpaperer.Models;

namespace Wallpaperer.Services;

public sealed class ThumbnailCache
{
    public const int MaxEdge = 256;

    private readonly string _directory;
    private readonly SemaphoreSlim _gate = new(4, 4);

    public ThumbnailCache(string directory)
    {
        _directory = directory;
        Directory.CreateDirectory(directory);
    }

    public static string DefaultDirectory()
    {
        var cache = Environment.GetEnvironmentVariable("XDG_CACHE_HOME");
        if (string.IsNullOrWhiteSpace(cache))
            cache = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".cache");
        return Path.Combine(cache, "wallpaperer", "thumbnails");
    }

    public async Task<ThumbnailResult> GetJpegAsync(
        string sourcePath,
        int maxEdge,
        CancellationToken cancellationToken,
        string? knownHash = null,
        string? knownVisualHash = null)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return CreateJpeg(sourcePath, maxEdge, knownHash, knownVisualHash);
        }
        finally
        {
            _gate.Release();
        }
    }

    private ThumbnailResult CreateJpeg(string sourcePath, int maxEdge, string? knownHash, string? knownVisualHash)
    {
        FileInfo info;
        try
        {
            info = new FileInfo(sourcePath);
            if (!info.Exists)
                return default;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return default;
        }

        var name = FileName(sourcePath, info.Length, info.LastWriteTimeUtc, maxEdge);
        var target = Path.Combine(_directory, name);
        var thumbnailReady = File.Exists(target) && new FileInfo(target).Length > 0;
        if (thumbnailReady && !string.IsNullOrEmpty(knownHash))
        {
            var knownVisual = string.IsNullOrEmpty(knownVisualHash) ? ImageVisualHash.FromFile(target) : null;
            return new ThumbnailResult(target, null, knownVisual);
        }

        byte[] encoded;
        try
        {
            encoded = File.ReadAllBytes(sourcePath);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return new ThumbnailResult(thumbnailReady ? target : null, null);
        }

        var hash = string.IsNullOrEmpty(knownHash) ? Convert.ToHexString(SHA256.HashData(encoded)) : null;
        if (thumbnailReady)
            return new ThumbnailResult(target, hash, VisualHash(target, knownVisualHash));

        using var bitmap = OrientedBitmap.Decode(encoded, maxEdge);
        if (bitmap is null)
            return new ThumbnailResult(null, hash);

        using var image = SKImage.FromBitmap(bitmap);
        using var data = image.Encode(SKEncodedImageFormat.Jpeg, 80);
        if (data is null)
            return new ThumbnailResult(null, hash);

        var temporary = target + ".tmp";
        using (var stream = File.Create(temporary))
            data.SaveTo(stream);

        File.Move(temporary, target, overwrite: true);
        return new ThumbnailResult(target, hash, VisualHash(target, knownVisualHash));
    }

    private static string? VisualHash(string thumbnailPath, string? knownVisualHash) =>
        string.IsNullOrEmpty(knownVisualHash) ? ImageVisualHash.FromFile(thumbnailPath) : null;

    public void DeleteExcept(IEnumerable<PictureRecord> live, int maxEdge)
    {
        var keep = new HashSet<string>(StringComparer.Ordinal);
        foreach (var picture in live)
            keep.Add(FileName(picture.Path, picture.Length, picture.LastWriteTimeUtc, maxEdge));

        if (!Directory.Exists(_directory))
            return;

        foreach (var file in Directory.EnumerateFiles(_directory))
        {
            var name = Path.GetFileName(file);
            if (name.EndsWith(".tmp", StringComparison.Ordinal) || !keep.Contains(name))
            {
                try
                {
                    File.Delete(file);
                }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
                {
                    // A thumbnail still open for reading can wait until the next scan.
                }
            }
        }
    }

    public readonly record struct ThumbnailResult(string? Path, string? ContentHash, string? VisualHash = null);

    internal static string FileName(string sourcePath, long length, DateTime lastWriteTimeUtc, int maxEdge)
    {
        var key = $"{sourcePath}|{length}|{lastWriteTimeUtc.Ticks}|{maxEdge}";
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key))).ToLowerInvariant() + ".jpg";
    }
}
