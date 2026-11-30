using Wallpaperer.Models;
using Wallpaperer.Services;

namespace Wallpaperer.Tests;

public class PictureCatalogStoreTests
{
    [Fact]
    public void A_saved_catalog_loads_the_same_pictures()
    {
        var directory = Path.Combine(Path.GetTempPath(), "wallpaperer-tests", Guid.NewGuid().ToString("n"));
        Directory.CreateDirectory(directory);
        try
        {
            var path = Path.Combine(directory, "picture-catalog.json");
            var store = new PictureCatalogStore(path);
            var written = new DateTime(2026, 11, 28, 12, 0, 0, DateTimeKind.Utc);
            var pictures = new List<PictureRecord>
            {
                new("/home/ross/Pictures/one.jpg", written, 3840, 2160, 1200),
                new("/home/ross/Pictures/two.png", written.AddMinutes(1), null, null, 40),
            };

            store.Save(pictures);
            var loaded = store.Load();

            Assert.Equal(pictures, loaded);

            pictures[0] = pictures[0] with { ContentHash = "ABC123", VisualHash = "00FF00FF00FF00FF" };
            store.Save(pictures);
            Assert.Equal("ABC123", store.Load()[0].ContentHash);
            Assert.Equal("00FF00FF00FF00FF", store.Load()[0].VisualHash);
            Assert.Null(store.Load()[1].ContentHash);
            Assert.Null(store.Load()[1].VisualHash);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void A_missing_or_broken_catalog_is_empty()
    {
        var directory = Path.Combine(Path.GetTempPath(), "wallpaperer-tests", Guid.NewGuid().ToString("n"));
        Directory.CreateDirectory(directory);
        try
        {
            var path = Path.Combine(directory, "picture-catalog.json");
            var store = new PictureCatalogStore(path);
            Assert.Empty(store.Load());

            File.WriteAllText(path, "{not json");
            Assert.Empty(store.Load());
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }
}
