using Wallpaperer.Services;

namespace Wallpaperer.Tests;

public class FileOpenerTests
{
    [Fact]
    public void Opening_a_file_uses_the_system_handler()
    {
        var start = FileOpener.Create("/home/ross/Pictures/photo.jpg");
        if (OperatingSystem.IsWindows())
        {
            Assert.Equal("/home/ross/Pictures/photo.jpg", start.FileName);
            Assert.True(start.UseShellExecute);
            return;
        }

        Assert.Equal(OperatingSystem.IsMacOS() ? "open" : "xdg-open", start.FileName);
        Assert.Equal("/home/ross/Pictures/photo.jpg", Assert.Single(start.ArgumentList));
        Assert.False(start.UseShellExecute);
    }

    [Fact]
    public void Opening_a_folder_uses_the_directory_that_contains_the_file()
    {
        var start = FileOpener.Create(Path.GetDirectoryName("/home/ross/Pictures/photo.jpg")!);
        if (OperatingSystem.IsWindows())
        {
            Assert.Equal("/home/ross/Pictures", start.FileName.Replace('\\', '/'));
            return;
        }

        Assert.Equal(OperatingSystem.IsMacOS() ? "open" : "xdg-open", start.FileName);
        Assert.Equal("/home/ross/Pictures", Assert.Single(start.ArgumentList));
    }
}
