using Wallpaperer.Services;

namespace Wallpaperer.Tests;

public class UserHomeTests
{
    [Fact]
    public void A_snap_scans_the_real_home_directory()
    {
        Assert.Equal("/home/ross", UserHome.PictureRoot("/home/ross", "/home/ross/snap/wallpaperer/x1"));
        Assert.Equal("/home/ross", UserHome.PictureRoot(null, "/home/ross"));
        Assert.Equal("/home/ross", UserHome.PictureRoot("  ", "/home/ross"));
    }
}
