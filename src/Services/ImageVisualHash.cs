using SkiaSharp;

namespace Wallpaperer.Services;

public static class ImageVisualHash
{
    public static string? FromFile(string path)
    {
        try
        {
            using var bitmap = SKBitmap.Decode(path);
            return bitmap is null ? null : FromBitmap(bitmap);
        }
        catch (Exception)
        {
            return null;
        }
    }

    public static string? FromBitmap(SKBitmap bitmap)
    {
        try
        {
            using var scaled = bitmap.Resize(
                new SKImageInfo(9, 8, SKColorType.Rgba8888, SKAlphaType.Opaque),
                new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.None));
            if (scaled is null)
                return null;

            ulong bits = 0;
            for (var y = 0; y < 8; y++)
            {
                for (var x = 0; x < 8; x++)
                {
                    var left = Luminance(scaled.GetPixel(x, y));
                    var right = Luminance(scaled.GetPixel(x + 1, y));
                    bits = (bits << 1) | (left > right ? 1ul : 0ul);
                }
            }

            return bits.ToString("X16");
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static int Luminance(SKColor color) => (color.Red * 299 + color.Green * 587 + color.Blue * 114) / 1000;
}
