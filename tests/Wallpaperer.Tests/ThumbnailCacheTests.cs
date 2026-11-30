using SkiaSharp;
using Wallpaperer.Models;
using Wallpaperer.Services;

namespace Wallpaperer.Tests;

public class ThumbnailCacheTests
{
    [Fact]
    public async Task Second_request_reuses_the_cached_file()
    {
        var root = Path.Combine(Path.GetTempPath(), "wallpaperer-tests", Guid.NewGuid().ToString("n"));
        Directory.CreateDirectory(root);
        try
        {
            var source = Path.Combine(root, "photo.png");
            using (var bitmap = new SKBitmap(8, 4))
            {
                bitmap.Erase(SKColors.Orange);
                using var image = SKImage.FromBitmap(bitmap);
                using var data = image.Encode(SKEncodedImageFormat.Png, 100);
                using var stream = File.Create(source);
                data!.SaveTo(stream);
            }

            var cache = new ThumbnailCache(Path.Combine(root, "cache"));
            var first = await cache.GetJpegAsync(source, 32, CancellationToken.None);
            var second = await cache.GetJpegAsync(source, 32, CancellationToken.None, first.ContentHash);
            Assert.False(string.IsNullOrEmpty(first.Path));
            Assert.False(string.IsNullOrEmpty(first.ContentHash));
            Assert.Equal(first.Path, second.Path);
            Assert.Null(second.ContentHash);
            Assert.True(new FileInfo(first.Path!).Length > 0);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task A_thumbnail_hash_matches_another_file_with_the_same_bytes()
    {
        var root = Path.Combine(Path.GetTempPath(), "wallpaperer-tests", Guid.NewGuid().ToString("n"));
        Directory.CreateDirectory(root);
        try
        {
            var firstPath = Path.Combine(root, "one.png");
            var secondPath = Path.Combine(root, "two.png");
            var bytes = new byte[16];
            using (var bitmap = new SKBitmap(8, 4))
            {
                bitmap.Erase(SKColors.Blue);
                using var image = SKImage.FromBitmap(bitmap);
                using var data = image.Encode(SKEncodedImageFormat.Png, 100);
                bytes = data!.ToArray();
            }

            File.WriteAllBytes(firstPath, bytes);
            File.WriteAllBytes(secondPath, bytes);
            var cache = new ThumbnailCache(Path.Combine(root, "cache"));
            var first = await cache.GetJpegAsync(firstPath, 32, CancellationToken.None);
            var second = await cache.GetJpegAsync(secondPath, 32, CancellationToken.None);

            Assert.Equal(first.ContentHash, second.ContentHash);
            Assert.False(string.IsNullOrEmpty(first.ContentHash));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void Thumbnails_for_pictures_no_longer_listed_are_removed()
    {
        var root = Path.Combine(Path.GetTempPath(), "wallpaperer-tests", Guid.NewGuid().ToString("n"));
        Directory.CreateDirectory(root);
        try
        {
            var cacheDirectory = Path.Combine(root, "cache");
            var cache = new ThumbnailCache(cacheDirectory);
            var written = new DateTime(2026, 11, 28, 12, 0, 0, DateTimeKind.Utc);
            var kept = new PictureRecord(Path.Combine(root, "kept.jpg"), written, 8, 4, 100);
            var removed = new PictureRecord(Path.Combine(root, "gone.jpg"), written, 8, 4, 100);
            var keptFile = Path.Combine(cacheDirectory, ThumbnailCache.FileName(kept.Path, kept.Length, kept.LastWriteTimeUtc, ThumbnailCache.MaxEdge));
            var removedFile = Path.Combine(cacheDirectory, ThumbnailCache.FileName(removed.Path, removed.Length, removed.LastWriteTimeUtc, ThumbnailCache.MaxEdge));
            File.WriteAllBytes(keptFile, [1, 2, 3]);
            File.WriteAllBytes(removedFile, [4, 5, 6]);
            File.WriteAllText(Path.Combine(cacheDirectory, "partial.jpg.tmp"), "tmp");

            cache.DeleteExcept([kept], ThumbnailCache.MaxEdge);

            Assert.True(File.Exists(keptFile));
            Assert.False(File.Exists(removedFile));
            Assert.False(File.Exists(Path.Combine(cacheDirectory, "partial.jpg.tmp")));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }
}
