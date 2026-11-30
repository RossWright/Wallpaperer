using SkiaSharp;
using Wallpaperer.Services;

namespace Wallpaperer.Tests;

public class ImageVisualHashTests
{
    [Fact]
    public void The_same_picture_keeps_one_visual_hash_when_the_pixels_match()
    {
        using var left = Gradient(32, 18, reverse: false);
        using var right = Gradient(32, 18, reverse: false);
        using var other = Gradient(32, 18, reverse: true);

        var hash = ImageVisualHash.FromBitmap(left);
        Assert.False(string.IsNullOrEmpty(hash));
        Assert.Equal(hash, ImageVisualHash.FromBitmap(right));
        Assert.NotEqual(hash, ImageVisualHash.FromBitmap(other));
    }

    private static SKBitmap Gradient(int width, int height, bool reverse)
    {
        var bitmap = new SKBitmap(width, height);
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                var shade = reverse ? width - 1 - x : x;
                bitmap.SetPixel(x, y, new SKColor((byte)(shade * 255 / width), (byte)(y * 255 / height), 40));
            }
        }

        return bitmap;
    }
}
