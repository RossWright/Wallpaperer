using System.ComponentModel;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Wallpaperer.Services;
using Wallpaperer.ViewModels;

namespace Wallpaperer.Views;

public partial class MainWindow : Window
{
    private bool _closeAfterApply;
    private bool _updatePrompted;

    public MainWindow()
    {
        InitializeComponent();
        var processes = new SystemProcessRunner();
        DataContext = new MainWindowViewModel(
            new MutterMonitorLayoutSource(processes),
            new GnomeWallpaperApplier(processes),
            new ThumbnailCache(ThumbnailCache.DefaultDirectory()),
            UiSettingsStore.Load(UiSettingsStore.DefaultPath()),
            new GnomeCurrentWallpaperSource(processes),
            new VelopackUpdateCheck(),
            preview: new GnomeDesktopPreview(processes),
            pictureCatalog: new PictureCatalogStore(PictureCatalogStore.DefaultPath()));
    }

    protected override void OnOpened(EventArgs e)
    {
        base.OnOpened(e);
        if (DataContext is not MainWindowViewModel viewModel)
            return;

        viewModel.PropertyChanged += OnViewModelPropertyChanged;
        Screens.Changed += OnScreensChanged;
        _ = viewModel.StartAsync(Screens);
    }

    private async void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(MainWindowViewModel.UpdateAvailable)
            || sender is not MainWindowViewModel viewModel
            || !viewModel.UpdateAvailable
            || _updatePrompted)
            return;

        _updatePrompted = true;
        var dialog = new UpdateDialog();
        var install = await dialog.ShowDialog<bool>(this);
        if (install)
            await viewModel.UpdateCommand.ExecuteAsync(null);
    }

    protected override void OnClosing(WindowClosingEventArgs e)
    {
        if (DataContext is MainWindowViewModel viewModel)
        {
            viewModel.PropertyChanged -= OnViewModelPropertyChanged;
            viewModel.Shutdown();
            if (viewModel.IsSettingWallpaper)
            {
                e.Cancel = true;
                if (!_closeAfterApply)
                {
                    _closeAfterApply = true;
                    viewModel.ApplyFinished += (_, _) => Close();
                }

                return;
            }
        }

        base.OnClosing(e);
    }

    private async void OnIgnoredFoldersClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not MainWindowViewModel viewModel)
            return;

        var dialog = new IgnoredFoldersDialog(viewModel);
        await dialog.ShowDialog(this);
    }

    private void OnShowHiddenClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is MainWindowViewModel viewModel)
            viewModel.ShowHiddenImages();
    }

    private void OnHideHiddenClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is MainWindowViewModel viewModel)
            viewModel.HideHiddenImages();
    }

    private void OnToggleDuplicatesClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is MainWindowViewModel viewModel)
            viewModel.ToggleDuplicateImages();
    }

    private void OnScreensChanged(object? sender, EventArgs e)
    {
        if (DataContext is MainWindowViewModel viewModel)
            _ = viewModel.ReloadMonitorsAsync(Screens);
    }
}
