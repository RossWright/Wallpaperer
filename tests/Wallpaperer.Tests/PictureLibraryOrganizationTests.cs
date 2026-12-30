using Wallpaperer.Services;

namespace Wallpaperer.Tests;

public class PictureLibraryOrganizationTests
{
    private static readonly string[] Pictures =
    [
        "/home/ross/Pictures/new.jpg",
        "/home/ross/Pictures/Trip/a.jpg",
        "/home/ross/Pictures/Trip/b.jpg",
        "/home/ross/Pictures/old.jpg",
    ];

    [Fact]
    public void Pins_and_hides_keep_folder_mates_together_and_survive_a_reload()
    {
        var pins = new List<LibraryPin>();
        var hiddenImages = new List<string>();
        var hiddenFolders = new List<string>();
        var shownImages = new List<string>();

        PictureLibraryOrganization.MoveImageToTop(pins, hiddenImages, hiddenFolders, shownImages, Pictures[3]);
        PictureLibraryOrganization.MoveFolderToTop(pins, hiddenImages, hiddenFolders, shownImages, Pictures[1], Pictures);
        var topped = PictureLibraryOrganization.Arrange(Pictures, pins, hiddenImages, hiddenFolders, shownImages, showHidden: false);
        Assert.Equal(
            ["/home/ross/Pictures/Trip/a.jpg", "/home/ross/Pictures/Trip/b.jpg", "/home/ross/Pictures/old.jpg", "/home/ross/Pictures/new.jpg"],
            topped.Paths);

        PictureLibraryOrganization.HideImage(pins, hiddenImages, shownImages, "/home/ross/Pictures/old.jpg");
        PictureLibraryOrganization.HideFolder(pins, hiddenImages, hiddenFolders, shownImages, "/home/ross/Pictures/Trip");
        var hidden = PictureLibraryOrganization.Arrange(Pictures, pins, hiddenImages, hiddenFolders, shownImages, showHidden: false);
        Assert.Equal(["/home/ross/Pictures/new.jpg"], hidden.Paths);
        Assert.Equal(3, hidden.HiddenCount);

        var revealed = PictureLibraryOrganization.Arrange(Pictures, pins, hiddenImages, hiddenFolders, shownImages, showHidden: true);
        Assert.Equal(
            ["/home/ross/Pictures/new.jpg", "/home/ross/Pictures/Trip/a.jpg", "/home/ross/Pictures/Trip/b.jpg", "/home/ross/Pictures/old.jpg"],
            revealed.Paths);

        var directory = Path.Combine(Path.GetTempPath(), "wallpaperer-tests", Guid.NewGuid().ToString("N"));
        var path = Path.Combine(directory, "ui-settings.json");
        try
        {
            var store = new UiSettingsStore(path, "3840x2160", autoApply: true, pins, hiddenImages, hiddenFolders, shownImages);
            store.Save();
            var loaded = UiSettingsStore.Load(path);
            Assert.Equal("3840x2160", loaded.SizeFilterId);
            Assert.True(loaded.AutoApply);
            Assert.Equal(hiddenFolders, loaded.HiddenFolders);
            Assert.Equal(hiddenImages, loaded.HiddenImages);
            Assert.Equal(pins, loaded.Pins);
            Assert.Equal(shownImages, loaded.ShownImages);
        }
        finally
        {
            if (Directory.Exists(directory))
                Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void Moving_one_image_out_of_a_hidden_folder_leaves_the_rest_hidden()
    {
        var pins = new List<LibraryPin>();
        var hiddenImages = new List<string>();
        var hiddenFolders = new List<string>();
        var shownImages = new List<string>();
        PictureLibraryOrganization.HideFolder(pins, hiddenImages, hiddenFolders, shownImages, "/home/ross/Pictures/Trip");
        PictureLibraryOrganization.MoveImageToTop(pins, hiddenImages, hiddenFolders, shownImages, "/home/ross/Pictures/Trip/b.jpg");

        var arranged = PictureLibraryOrganization.Arrange(Pictures, pins, hiddenImages, hiddenFolders, shownImages, showHidden: false);
        Assert.Equal(["/home/ross/Pictures/Trip/b.jpg", "/home/ross/Pictures/new.jpg", "/home/ross/Pictures/old.jpg"], arranged.Paths);
        Assert.Equal(1, arranged.HiddenCount);
    }

    [Fact]
    public void Hiding_a_parent_folder_hides_copies_in_its_subfolders()
    {
        var pictures = new[]
        {
            "/home/ross/Pictures/Sets/One/cat.jpg",
            "/home/ross/Pictures/Sets/Two/cat.jpg",
            "/home/ross/Pictures/keep.jpg",
        };
        var pins = new List<LibraryPin>();
        var hiddenImages = new List<string>();
        var hiddenFolders = new List<string>();
        var shownImages = new List<string>();
        PictureLibraryOrganization.HideFolder(pins, hiddenImages, hiddenFolders, shownImages, "/home/ross/Pictures/Sets");

        var hidden = PictureLibraryOrganization.Arrange(pictures, pins, hiddenImages, hiddenFolders, shownImages, showHidden: false);
        Assert.Equal(["/home/ross/Pictures/keep.jpg"], hidden.Paths);

        PictureLibraryOrganization.ShowImage(hiddenImages, hiddenFolders, shownImages, pictures[0]);
        var oneShown = PictureLibraryOrganization.Arrange(pictures, pins, hiddenImages, hiddenFolders, shownImages, showHidden: false);
        Assert.Equal(["/home/ross/Pictures/Sets/One/cat.jpg", "/home/ross/Pictures/keep.jpg"], oneShown.Paths);

        PictureLibraryOrganization.HideFolder(pins, hiddenImages, hiddenFolders, shownImages, "/home/ross/Pictures/Sets/One");
        Assert.Equal([Path.GetFullPath("/home/ross/Pictures/Sets")], hiddenFolders);

        PictureLibraryOrganization.ShowFolder(hiddenFolders, "/home/ross/Pictures/Sets");
        var restored = PictureLibraryOrganization.Arrange(pictures, pins, hiddenImages, hiddenFolders, shownImages, showHidden: false);
        Assert.Equal(pictures, restored.Paths);
    }

    [Fact]
    public void Hiding_a_parent_removes_hidden_folders_nested_inside_it()
    {
        var pins = new List<LibraryPin>();
        var hiddenImages = new List<string>();
        var hiddenFolders = new List<string>
        {
            "/home/ross/Pictures/Sets/One",
            "/home/ross/Pictures/Trip",
        };
        var shownImages = new List<string>();

        PictureLibraryOrganization.HideFolder(pins, hiddenImages, hiddenFolders, shownImages, "/home/ross/Pictures/Sets");

        Assert.Equal(
            [Path.GetFullPath("/home/ross/Pictures/Sets"), Path.GetFullPath("/home/ross/Pictures/Trip")],
            hiddenFolders.Order(StringComparer.Ordinal));
    }

    [Fact]
    public void The_hide_folder_menu_lists_ancestors_up_through_home()
    {
        var home = PictureLibraryOrganization.Normalize(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));
        var image = Path.Combine(home, "Pictures", "Sets", "One", "cat.jpg");
        var ancestors = PictureLibraryOrganization.AncestorFolders(image);

        Assert.Equal(
            [
                Path.Combine(home, "Pictures", "Sets", "One"),
                Path.Combine(home, "Pictures", "Sets"),
                Path.Combine(home, "Pictures"),
                home,
            ],
            ancestors);
        Assert.Equal(Path.Combine("Pictures", "Sets", "One"), PictureLibraryOrganization.DisplayFolder(ancestors[0]));
    }

    [Fact]
    public void A_long_folder_label_drops_the_base_and_keeps_the_tail()
    {
        var family = "dropbox/archive/2025/facebook-scans/family";
        var scans = "dropbox/archive/2025/facebook-scans";

        Assert.Equal(
            ".../facebook-scans/family",
            PictureLibraryOrganization.ShortenFolderLabel(family, text => text.Length <= ".../facebook-scans/family".Length));
        Assert.Equal(
            ".../2025/facebook-scans",
            PictureLibraryOrganization.ShortenFolderLabel(scans, text => text.Length <= ".../2025/facebook-scans".Length));
        Assert.Equal("Pictures/Sets", PictureLibraryOrganization.ShortenFolderLabel("Pictures/Sets", text => text.Length <= 40));
        Assert.Equal("aaaaaaaaa...", PictureLibraryOrganization.ShortenFolderLabel(new string('a', 40), text => text.Length <= 12));
    }

    [Fact]
    public void Pinning_a_chosen_folder_lifts_the_pictures_directly_inside_it()
    {
        var pins = new List<LibraryPin>();
        var hiddenImages = new List<string>();
        var hiddenFolders = new List<string>();
        var shownImages = new List<string>();
        PictureLibraryOrganization.PinFolder(pins, hiddenImages, hiddenFolders, shownImages, "/home/ross/Pictures", Pictures);

        var pinned = PictureLibraryOrganization.Arrange(Pictures, pins, hiddenImages, hiddenFolders, shownImages, showHidden: false);
        Assert.Equal(
            ["/home/ross/Pictures/new.jpg", "/home/ross/Pictures/old.jpg", "/home/ross/Pictures/Trip/a.jpg", "/home/ross/Pictures/Trip/b.jpg"],
            pinned.Paths);
    }

    [Fact]
    public void Duplicate_copies_keep_the_first_image()
    {
        var paths = new[]
        {
            "/home/ross/Pictures/new.jpg",
            "/home/ross/Dropbox/new.jpg",
            "/home/ross/Archive/new.jpg",
            "/home/ross/Pictures/Trip/a.jpg",
            "/home/ross/Pictures/Trip/a-copy.jpg",
            "/home/ross/Pictures/solo.jpg",
        };
        var pictures = paths.Select(path => new DuplicateCandidate(
            path,
            3840,
            2160,
            100,
            path.Contains("solo", StringComparison.Ordinal) ? null : path.Contains("Trip", StringComparison.Ordinal) ? "pair" : "same",
            null)).ToArray();

        var kept = PictureLibraryOrganization.HideDuplicateCopies(pictures);

        Assert.Equal(
            [
                "/home/ross/Pictures/new.jpg",
                "/home/ross/Pictures/Trip/a.jpg",
                "/home/ross/Pictures/solo.jpg",
            ],
            kept);
    }

    [Fact]
    public void A_looser_visual_match_keeps_the_larger_file_at_the_same_resolution()
    {
        const ulong smaller = 0xB193F9F555716D9A;
        const ulong larger = 0xB193F9F555796D9A;
        var pictures = new DuplicateCandidate[]
        {
            new("/home/ross/Pictures/Wallpaper/25420.jpg", 3840, 2160, 1_747_382, "small", smaller),
            new("/home/ross/Pictures/Wallpaper/599133.jpg", 3840, 2160, 3_360_388, "large", larger),
            new("/home/ross/Pictures/Wallpaper/4k/other-size.jpg", 1920, 1080, 9_000_000, "other", smaller),
            new("/home/ross/Pictures/Wallpaper/unrelated.jpg", 3840, 2160, 500, "nope", smaller ^ 0b11),
        };

        var kept = PictureLibraryOrganization.HideDuplicateCopies(pictures);

        Assert.Equal(
            [
                "/home/ross/Pictures/Wallpaper/599133.jpg",
                "/home/ross/Pictures/Wallpaper/4k/other-size.jpg",
                "/home/ross/Pictures/Wallpaper/unrelated.jpg",
            ],
            kept);
    }

    [Fact]
    public void Saved_wallpapers_stay_first_even_when_their_folder_is_hidden()
    {
        var newest = new[]
        {
            "/cache/wallpaperer-20240601000000.jpg",
            "/home/ross/Pictures/new.jpg",
            "/cache/wallpaperer-20240101000000.jpg",
            "/cache/other.jpg",
            "/home/ross/Pictures/old.jpg",
        };
        var pins = new List<LibraryPin> { new(LibraryPin.Image, "/home/ross/Pictures/old.jpg") };
        var hiddenFolders = new List<string> { "/cache" };
        var leading = newest
            .Where(path => path.Contains("wallpaperer-", StringComparison.Ordinal))
            .Select(PictureLibraryOrganization.Normalize)
            .ToHashSet(StringComparer.Ordinal);

        var arranged = PictureLibraryOrganization.Arrange(newest, pins, [], hiddenFolders, [], showHidden: false, leading);

        Assert.Equal(
            [
                "/cache/wallpaperer-20240601000000.jpg",
                "/cache/wallpaperer-20240101000000.jpg",
                "/home/ross/Pictures/old.jpg",
                "/home/ross/Pictures/new.jpg",
            ],
            arranged.Paths);
        Assert.Equal(1, arranged.HiddenCount);
    }

    [Fact]
    public void Saved_wallpapers_keep_the_more_recent_copy()
    {
        var older = new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        var newer = new DateTime(2024, 6, 1, 0, 0, 0, DateTimeKind.Utc);
        var pictures = new DuplicateCandidate[]
        {
            new("/wallpapers/span-old.jpg", 11520, 2185, 9_000_000, "same", null, older),
            new("/wallpapers/span-new.jpg", 11520, 2185, 1_000, "same", null, newer),
            new("\0", 11520, 2185, 1_000, "same", null, DateTime.MinValue),
            new("/wallpapers/span-other.jpg", 1920, 1080, 10, "same", null, newer),
        };

        var choice = PictureLibraryOrganization.ChooseDuplicate(pictures, "\0", keepNewest: true);

        Assert.Equal("/wallpapers/span-new.jpg", choice.Keep);
        Assert.Equal(["/wallpapers/span-old.jpg", "\0"], choice.Discard);
        Assert.Equal(
            ["/wallpapers/span-new.jpg", "/wallpapers/span-other.jpg"],
            PictureLibraryOrganization.HideDuplicateCopies(pictures.Where(picture => picture.Path != "\0").ToArray(), keepNewest: true));
    }
}