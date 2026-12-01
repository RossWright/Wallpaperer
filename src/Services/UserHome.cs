using RossWright.MetalInjection;

namespace Wallpaperer.Services;

public interface IPictureRoot
{
    string Directory();
}

[Singleton<IPictureRoot>]
public sealed class LinuxPictureRoot : IPictureRoot
{
    public string Directory() => UserHome.Directory();
}

public static class UserHome
{
    public static bool IsSnap => !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("SNAP"));

    public static string Directory() =>
        PictureRoot(
            Environment.GetEnvironmentVariable("SNAP_REAL_HOME"),
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));

    public static string PictureRoot(string? snapRealHome, string profile) =>
        string.IsNullOrWhiteSpace(snapRealHome) ? profile : snapRealHome;
}
