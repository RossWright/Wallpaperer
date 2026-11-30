using Wallpaperer.Models;
using Wallpaperer.Services;

namespace Wallpaperer.Tests;

public class ImageHashTests
{
    [Fact]
    public void Identical_files_share_a_hash_and_an_unchanged_file_reuses_it()
    {
        var directory = Path.Combine(Path.GetTempPath(), "wallpaperer-tests", Guid.NewGuid().ToString("n"));
        Directory.CreateDirectory(directory);
        try
        {
            var first = Path.Combine(directory, "one.jpg");
            var second = Path.Combine(directory, "two.jpg");
            var other = Path.Combine(directory, "other.jpg");
            File.WriteAllBytes(first, [1, 2, 3, 4]);
            File.WriteAllBytes(second, [1, 2, 3, 4]);
            File.WriteAllBytes(other, [1, 2, 3, 5]);

            var hash = ImageHash.TryCompute(first);
            Assert.False(string.IsNullOrEmpty(hash));
            Assert.Equal(hash, ImageHash.TryCompute(second));
            Assert.NotEqual(hash, ImageHash.TryCompute(other));

            var info = new FileInfo(first);
            var stored = new PictureRecord(first, info.LastWriteTimeUtc, 1, 1, info.Length, hash);
            Assert.Equal(hash, ImageHash.Reuse(stored, info.Length, info.LastWriteTimeUtc));
            Assert.Null(ImageHash.Reuse(stored, info.Length + 1, info.LastWriteTimeUtc));
            Assert.Null(ImageHash.Reuse(stored with { ContentHash = null }, info.Length, info.LastWriteTimeUtc));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }
}
