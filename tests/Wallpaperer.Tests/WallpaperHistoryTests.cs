using SkiaSharp;
using Wallpaperer.Services;

namespace Wallpaperer.Tests;

public class WallpaperHistoryTests
{
    [Fact]
    public void A_repeat_of_the_same_wallpaper_keeps_the_newer_saved_file()
    {
        var directory = TempDirectory();
        try
        {
            using var bitmap = Solid(10, 8, SKColors.DarkRed);
            var first = WallpaperHistory.Prepare(bitmap, directory, new DateTimeOffset(2024, 1, 1, 0, 0, 0, TimeSpan.Zero));
            var newer = Path.Combine(directory, "wallpaperer-20240601000000.jpg");
            File.Copy(first.Path, newer);
            File.SetLastWriteTimeUtc(first.Path, new DateTime(2024, 1, 1, 0, 0, 0, DateTimeKind.Utc));
            File.SetLastWriteTimeUtc(newer, new DateTime(2024, 6, 1, 0, 0, 0, DateTimeKind.Utc));

            var repeat = WallpaperHistory.Prepare(bitmap, directory);

            Assert.Equal(Path.GetFullPath(newer), repeat.Path);
            Assert.Contains(Path.GetFullPath(first.Path), repeat.Replace);
            Assert.Equal(2, Directory.GetFiles(directory, "wallpaperer-*.jpg").Length);
            WallpaperHistory.Commit(repeat.Replace);
            Assert.Equal(Path.GetFullPath(newer), Assert.Single(Directory.GetFiles(directory, "wallpaperer-*.jpg")));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void A_different_wallpaper_is_saved_beside_the_older_one()
    {
        var directory = TempDirectory();
        try
        {
            using var firstBitmap = Marked(32, 16, 0);
            using var secondBitmap = Marked(32, 16, 31);
            var first = WallpaperHistory.Prepare(firstBitmap, directory, new DateTimeOffset(2024, 1, 1, 0, 0, 0, TimeSpan.Zero));
            var second = WallpaperHistory.Prepare(secondBitmap, directory, new DateTimeOffset(2024, 2, 1, 0, 0, 0, TimeSpan.Zero));

            Assert.NotEqual(first.Path, second.Path);
            Assert.Empty(second.Replace);
            Assert.Equal(2, Directory.GetFiles(directory, "wallpaperer-*.jpg").Length);
            var listed = WallpaperHistory.Include([], directory);
            Assert.Equal(2, listed.Count);
            Assert.All(listed, picture => Assert.Equal((32, 16), (picture.PixelWidth, picture.PixelHeight)));
            Assert.Contains(listed, picture => WallpaperHistory.IsSavedWallpaper(picture.Path, directory));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    private static SKBitmap Marked(int width, int height, int markX)
    {
        var bitmap = new SKBitmap(width, height, SKColorType.Rgba8888, SKAlphaType.Opaque);
        using var canvas = new SKCanvas(bitmap);
        canvas.Clear(SKColors.Black);
        using var paint = new SKPaint { Color = SKColors.White };
        canvas.DrawRect(markX, 0, 1, height, paint);
        return bitmap;
    }

    private static SKBitmap Solid(int width, int height, SKColor color)
    {
        var bitmap = new SKBitmap(width, height, SKColorType.Rgba8888, SKAlphaType.Opaque);
        using var canvas = new SKCanvas(bitmap);
        canvas.Clear(color);
        return bitmap;
    }

    private static string TempDirectory()
    {
        var path = Path.Combine(Path.GetTempPath(), "wallpaperer-tests", Guid.NewGuid().ToString("n"));
        Directory.CreateDirectory(path);
        return path;
    }
}
