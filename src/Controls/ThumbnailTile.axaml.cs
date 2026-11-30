using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using Wallpaperer.Services;
using Wallpaperer.ViewModels;

namespace Wallpaperer.Controls;

public partial class ThumbnailTile : UserControl
{
    private PictureItemViewModel? _item;
    private PointerPressedEventArgs? _press;
    private Point _origin;
    private Point _pointer;
    private bool _dragging;

    public ThumbnailTile()
    {
        InitializeComponent();
        var menu = new ContextMenu { MaxHeight = 720 };
        menu.Opening += (_, _) =>
        {
            try
            {
                PopulateMenu(menu);
            }
            catch (Exception)
            {
                if (menu.Items.Count > 0 || _item is null)
                    return;

                var picture = _item;
                var viewModel = TopLevel.GetTopLevel(this)?.DataContext as MainWindowViewModel;
                menu.Items.Add(CommandItem("Open this image", () => OpenPicture(viewModel, picture.Path)));
                menu.Items.Add(CommandItem("Open folder", () => OpenContainingFolder(viewModel, picture.Path)));
            }
        };
        ContextMenu = menu;
        PointerPressed += OnPointerPressed;
        PointerMoved += OnPointerMoved;
        PointerReleased += OnPointerReleased;
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        BindItem();
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        BindItem();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        _press = null;
        base.OnDetachedFromVisualTree(e);
    }

    private void BindItem()
    {
        var next = DataContext as PictureItemViewModel;
        if (!ReferenceEquals(next, _item))
        {
            if (next is not null)
                _item?.ReleaseThumbnail();
            _item = next;
        }

        if (_item is null || _item.Thumbnail is not null)
            return;

        if (TopLevel.GetTopLevel(this)?.DataContext is MainWindowViewModel viewModel)
            _ = LoadAndRememberAsync(viewModel, _item);
    }

    private async Task LoadAndRememberAsync(MainWindowViewModel viewModel, PictureItemViewModel item)
    {
        var identity = await item.LoadThumbnailAsync(viewModel.Thumbnails);
        if (identity.ContentHash is null && identity.VisualHash is null)
            return;

        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            if (ReferenceEquals(_item, item))
                viewModel.RememberPictureIdentity(item, identity.ContentHash, identity.VisualHash);
        });
    }

    private void OnPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        _pointer = e.GetPosition(this);
        if (_item is null || !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
            return;

        _press = e;
        _origin = e.GetPosition(this);
        _dragging = false;
        e.Pointer.Capture(this);
        e.Handled = true;
    }

    private async void OnPointerMoved(object? sender, PointerEventArgs e)
    {
        _pointer = e.GetPosition(this);
        if (_press is null || _dragging || _item is null)
            return;
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
        {
            _press = null;
            return;
        }

        var point = _pointer;
        if (Math.Abs(point.X - _origin.X) < 6 && Math.Abs(point.Y - _origin.Y) < 6)
            return;

        _dragging = true;
        var press = _press;
        _press = null;
        e.Pointer.Capture(null);
        var transfer = new DataTransfer();
        transfer.Add(DataTransferItem.Create(PictureDrag.Format, _item.Path));
        try
        {
            await DragDrop.DoDragDropAsync(press, transfer, DragDropEffects.Copy);
        }
        catch (Exception)
        {
            // The pointer was released before the drag platform accepted it.
        }
        finally
        {
            _dragging = false;
        }
    }

    private async void OnPointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        var press = _press;
        var item = _item;
        _press = null;
        e.Pointer.Capture(null);
        if (press is null || _dragging || item is null || e.InitialPressMouseButton != MouseButton.Left)
            return;

        if (TopLevel.GetTopLevel(this)?.DataContext is MainWindowViewModel viewModel)
            await viewModel.AssignSelectionAsync(item.Path);
    }

    private void PopulateMenu(ContextMenu menu)
    {
        menu.Items.Clear();
        if (_item is null)
            return;

        var viewModel = TopLevel.GetTopLevel(this)?.DataContext as MainWindowViewModel;
        var picture = _item;
        menu.Items.Add(CommandItem("Open this image", () => OpenPicture(viewModel, picture.Path)));
        menu.Items.Add(CommandItem("Open folder", () => OpenContainingFolder(viewModel, picture.Path)));
        if (viewModel is not null && viewModel.IsSavedWallpaper(picture.Path))
            return;
        if (viewModel is not null && viewModel.IsPictureHidden(picture.Path))
        {
            menu.Items.Add(CommandItem("Show this image", () => viewModel.ShowImage(picture)));
            return;
        }

        menu.Items.Add(CommandItem("Move image to top", () => viewModel?.MoveImageToTop(picture)));
        var folders = PictureLibraryOrganization.AncestorFolders(picture.Path);
        if (folders.Count > 0)
            menu.Items.Add(FolderMenu("Move folder to top", folders, folder => viewModel?.MoveFolderToTop(folder)));
        menu.Items.Add(CommandItem("Hide this image", () => viewModel?.HideImage(picture)));
        if (folders.Count > 0)
            menu.Items.Add(FolderMenu("Hide folder", folders, folder => viewModel?.HideFolder(folder)));
    }

    private MenuItem FolderItem(string folder, Action action, double limit)
    {
        var full = PictureLibraryOrganization.DisplayFolder(folder);
        var text = PictureLibraryOrganization.ShortenFolderLabel(full, candidate => MeasuredTextWidth(candidate) <= limit);
        var item = new MenuItem
        {
            Header = new TextBlock
            {
                Text = text,
                MaxWidth = limit,
            },
        };
        ToolTip.SetTip(item, full);
        item.Click += (_, args) =>
        {
            action();
            args.Handled = true;
        };
        return item;
    }

    private MenuItem FolderMenu(string header, IReadOnlyList<string> folders, Action<string> action)
    {
        var item = new MenuItem { Header = header };
        var limit = FolderLabelWidth();
        foreach (var folder in folders)
        {
            var chosen = folder;
            item.Items.Add(FolderItem(chosen, () => action(chosen), limit));
        }

        return item;
    }

    private double FolderLabelWidth()
    {
        var top = TopLevel.GetTopLevel(this);
        var origin = top is null ? null : this.TranslatePoint(_pointer, top);
        if (top is null || origin is null)
            return 240;

        var parentWidth = MeasuredTextWidth("Move folder to top") + 96;
        var besideMenu = top.ClientSize.Width - origin.Value.X - parentWidth - 80;
        // The submenu clamps to the window and clips whatever does not fit.
        // Keeping the label inside a modest width leaves the tail, which is
        // the part that distinguishes these folders.
        return Math.Clamp(besideMenu, 180, 280);
    }

    private static double MeasuredTextWidth(string text)
    {
        try
        {
            // FontFamily.Default follows the platform font. A font with no
            // character map makes FormattedText throw and closes the window.
            var formatted = new FormattedText(
                text,
                CultureInfo.CurrentCulture,
                FlowDirection.LeftToRight,
                new Typeface(new FontFamily("avares://Avalonia.Fonts.Inter/Assets#Inter")),
                14,
                null);
            return formatted.Width * 1.45;
        }
        catch (Exception)
        {
            return text.Length * 8;
        }
    }

    private static void OpenPicture(MainWindowViewModel? viewModel, string path) =>
        OpenWith(viewModel, () => FileOpener.Open(path));

    private static void OpenContainingFolder(MainWindowViewModel? viewModel, string path) =>
        OpenWith(viewModel, () => FileOpener.OpenFolder(path));

    private static void OpenWith(MainWindowViewModel? viewModel, Action open)
    {
        try
        {
            open();
        }
        catch (Exception exception)
        {
            if (viewModel is not null)
                viewModel.Status = exception.Message;
        }
    }

    private static MenuItem CommandItem(string header, Action action)
    {
        var item = new MenuItem { Header = header };
        item.Click += (_, args) =>
        {
            action();
            args.Handled = true;
        };
        return item;
    }
}
