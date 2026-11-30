using System.Security.Cryptography;
using Wallpaperer.Models;

namespace Wallpaperer.Services;

public static class ImageHash
{
    public static string? TryCompute(string path)
    {
        try
        {
            using var stream = File.OpenRead(path);
            return Convert.ToHexString(SHA256.HashData(stream));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    public static string? Reuse(PictureRecord? previous, long length, DateTime modifiedUtc)
    {
        if (previous is null
            || previous.Length != length
            || previous.LastWriteTimeUtc != modifiedUtc
            || string.IsNullOrEmpty(previous.ContentHash))
            return null;

        return previous.ContentHash;
    }
}
