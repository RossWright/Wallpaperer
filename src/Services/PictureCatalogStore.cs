using System.Text.Json;
using System.Text.Json.Serialization;
using Wallpaperer.Models;

namespace Wallpaperer.Services;

public sealed class PictureCatalogStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    private readonly string _path;

    public PictureCatalogStore(string path) => _path = path;

    public static string DefaultPath()
    {
        var share = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        return Path.Combine(share, "wallpaperer", "picture-catalog.json");
    }

    public IReadOnlyList<PictureRecord> Load()
    {
        try
        {
            if (!File.Exists(_path))
                return [];

            var file = JsonSerializer.Deserialize<CatalogFile>(File.ReadAllBytes(_path), JsonOptions);
            if (file?.Images is null)
                return [];

            var pictures = new List<PictureRecord>(file.Images.Count);
            foreach (var image in file.Images)
            {
                if (string.IsNullOrWhiteSpace(image.Path) || image.ModifiedUtcTicks <= 0)
                    continue;

                pictures.Add(new PictureRecord(
                    image.Path,
                    new DateTime(image.ModifiedUtcTicks, DateTimeKind.Utc),
                    image.Width,
                    image.Height,
                    image.Length,
                    image.Hash,
                    image.VisualHash));
            }

            return pictures;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException)
        {
            return [];
        }
    }

    public void Save(IReadOnlyList<PictureRecord> pictures)
    {
        try
        {
            var directory = Path.GetDirectoryName(_path);
            if (!string.IsNullOrEmpty(directory))
                Directory.CreateDirectory(directory);

            var images = new List<CatalogImage>(pictures.Count);
            foreach (var picture in pictures)
            {
                images.Add(new CatalogImage(
                    picture.Path,
                    picture.LastWriteTimeUtc.Ticks,
                    picture.Length,
                    picture.PixelWidth,
                    picture.PixelHeight,
                    picture.ContentHash,
                    picture.VisualHash));
            }

            var temporary = _path + ".tmp";
            File.WriteAllBytes(temporary, JsonSerializer.SerializeToUtf8Bytes(new CatalogFile(images), JsonOptions));
            File.Move(temporary, _path, overwrite: true);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // The library still updates for this session.
        }
    }

    private sealed record CatalogFile(
        [property: JsonPropertyName("images")] List<CatalogImage>? Images);

    private sealed record CatalogImage(
        [property: JsonPropertyName("path")] string Path,
        [property: JsonPropertyName("modifiedUtcTicks")] long ModifiedUtcTicks,
        [property: JsonPropertyName("length")] long Length,
        [property: JsonPropertyName("width")] int? Width,
        [property: JsonPropertyName("height")] int? Height,
        [property: JsonPropertyName("hash")] string? Hash = null,
        [property: JsonPropertyName("visualHash")] string? VisualHash = null);
}
