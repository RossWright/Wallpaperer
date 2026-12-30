using Wallpaperer.Models;
using Wallpaperer.Services;

namespace Wallpaperer.Tests;

public sealed class AppDataDirectoryTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "wallpaperer-tests", Guid.NewGuid().ToString("n"));
    private string Legacy => Path.Combine(_root, "Local", "wallpaperer");
    private string Target => Path.Combine(_root, "Roaming", "Wallpaperer");

    public AppDataDirectoryTests() => Directory.CreateDirectory(Legacy);

    public void Dispose() => Directory.Delete(_root, recursive: true);

    [Fact]
    public void Windows_data_lives_outside_the_install_folder()
    {
        Assert.Equal(Path.Combine("roaming", "Wallpaperer"), AppDataDirectory.Choose(true, "roaming", "local"));
        Assert.Equal(Path.Combine("local", "wallpaperer"), AppDataDirectory.Choose(false, "roaming", "local"));
    }

    [Fact]
    public void Migration_moves_wallpapers_and_rewrites_saved_paths()
    {
        var old = Path.Combine(Legacy, "wallpaperer-20260101000000.jpg");
        var moved = Path.Combine(Target, "wallpaperer-20260101000000.jpg");
        var other = Path.Combine(_root, "Pictures", "cat.jpg");
        var stamp = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        File.WriteAllText(old, "jpeg");
        File.SetLastWriteTimeUtc(old, stamp);
        File.WriteAllText(Path.Combine(Legacy, "Update.exe"), "installer");
        new UiSettingsStore(Path.Combine(Legacy, "ui-settings.json"), "any", true,
            [new LibraryPin(LibraryPin.Image, old)], [old, other], [Legacy]).Save();
        new PictureCatalogStore(Path.Combine(Legacy, "picture-catalog.json"))
            .Save([new PictureRecord(old, stamp, 10, 10, 4), new PictureRecord(other, stamp, 10, 10, 4)]);

        string? repointed = null;
        AppDataDirectory.Migrate(Legacy, Target, map =>
        {
            Assert.True(File.Exists(old));
            repointed = map(old);
        });

        Assert.Equal(moved, repointed);
        Assert.Equal(stamp, File.GetLastWriteTimeUtc(moved));
        Assert.Equal(["Update.exe"], Directory.GetFiles(Legacy).Select(Path.GetFileName));
        var settings = UiSettingsStore.Load(Path.Combine(Target, "ui-settings.json"));
        Assert.True(settings.AutoApply);
        Assert.Equal(moved, Assert.Single(settings.Pins).Path);
        Assert.Equal([moved, other], settings.HiddenImages);
        Assert.Equal([Target], settings.HiddenFolders);
        Assert.Equal([moved, other],
            new PictureCatalogStore(Path.Combine(Target, "picture-catalog.json")).Load().Select(p => p.Path));
    }

    [Fact]
    public void Migration_keeps_newer_settings_and_can_resume()
    {
        var old = Path.Combine(Legacy, "wallpaperer-20260101000000.jpg");
        File.WriteAllText(old, "jpeg");
        new UiSettingsStore(Path.Combine(Legacy, "ui-settings.json"), "old").Save();
        new UiSettingsStore(Path.Combine(Target, "ui-settings.json"), "new").Save();

        Assert.Throws<IOException>(() => AppDataDirectory.Migrate(Legacy, Target, _ => throw new IOException()));
        Assert.True(File.Exists(old));

        AppDataDirectory.Migrate(Legacy, Target, _ => { });
        Assert.False(File.Exists(old));
        Assert.Equal("new", UiSettingsStore.Load(Path.Combine(Target, "ui-settings.json")).SizeFilterId);
    }

    [Theory]
    [InlineData(0x0200, false)] // mouse move
    [InlineData(0x0202, false)] // button up
    [InlineData(0x0101, false)] // key up
    [InlineData(0x0100, true)]
    [InlineData(0x0201, true)]
    public void Preview_ends_on_a_key_or_click(int message, bool expected) =>
        Assert.Equal(expected, WindowsDesktopPreview.Dismisses(message));
}
