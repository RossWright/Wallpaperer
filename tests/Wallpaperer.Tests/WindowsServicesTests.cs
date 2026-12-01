using Microsoft.Extensions.DependencyInjection;
using Wallpaperer.Services;
using Wallpaperer.ViewModels;

namespace Wallpaperer.Tests;

public class WindowsPictureRootTests
{
    [Fact]
    public void Chooses_pictures_when_that_folder_exists()
    {
        var root = Path.Combine(Path.GetTempPath(), "wallpaperer-tests", Guid.NewGuid().ToString("n"));
        var pictures = Path.Combine(root, "Pictures");
        Directory.CreateDirectory(pictures);
        try
        {
            Assert.Equal(pictures, WindowsPictureRoot.Choose(pictures, root));
            Assert.Equal(root, WindowsPictureRoot.Choose(Path.Combine(root, "missing"), root));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }
}

public class WindowsWallpaperApplierTests
{
    [Fact]
    public async Task A_missing_file_is_rejected_before_the_desktop_is_touched()
    {
        var applier = new WindowsWallpaperApplier();
        var missing = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("n") + ".jpg");

        var exception = await Assert.ThrowsAsync<WallpaperApplyException>(
            () => applier.ApplyAsync(missing, CancellationToken.None));

        Assert.Contains("missing", exception.Message, StringComparison.OrdinalIgnoreCase);
    }
}

public class AppServicesTests
{
    [Fact]
    public void Startup_registers_the_services_for_this_operating_system()
    {
        var provider = AppServices.CreateProvider();
        var applier = provider.GetRequiredService<IWallpaperApplier>();
        var preview = provider.GetRequiredService<IDesktopPreview>();
        var layout = provider.GetRequiredService<IMonitorLayoutSource>();
        var pictures = provider.GetRequiredService<IPictureRoot>();
        if (OperatingSystem.IsWindows())
        {
            Assert.IsType<WindowsWallpaperApplier>(applier);
            Assert.IsType<WindowsDesktopPreview>(preview);
            Assert.IsType<WindowsMonitorLayoutSource>(layout);
            Assert.IsType<WindowsPictureRoot>(pictures);
        }
        else
        {
            Assert.IsType<GnomeWallpaperApplier>(applier);
            Assert.IsType<GnomeDesktopPreview>(preview);
            Assert.IsType<GnomeMonitorLayoutSource>(layout);
            Assert.IsType<LinuxPictureRoot>(pictures);
        }

        Assert.IsType<MainWindowViewModel>(provider.GetRequiredService<MainWindowViewModel>());
    }
}
