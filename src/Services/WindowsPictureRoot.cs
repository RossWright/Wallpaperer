using RossWright.MetalInjection;

namespace Wallpaperer.Services;

[Singleton<IPictureRoot>]
public sealed class WindowsPictureRoot : IPictureRoot
{
    public string Directory() => Choose(
        Environment.GetFolderPath(Environment.SpecialFolder.MyPictures),
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));

    public static string Choose(string? pictures, string profile) =>
        !string.IsNullOrWhiteSpace(pictures) && System.IO.Directory.Exists(pictures) ? pictures : profile;
}
