using System.ComponentModel;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Microsoft.Extensions.DependencyInjection;
using Wallpaperer.ViewModels;
using Wallpaperer.Watcher;

namespace Wallpaperer.Views;

public partial class MainWindow : Window
{
    private bool _closeAfterApply;
    private bool _updatePrompted;
    private LocalChannel? _channel;

    public MainWindow()
    {
        InitializeComponent();
        DataContext = AppServices.Provider.GetRequiredService<MainWindowViewModel>();
    }

    protected override void OnOpened(EventArgs e)
    {
        base.OnOpened(e);
        if (DataContext is not MainWindowViewModel viewModel)
            return;

        viewModel.PropertyChanged += OnViewModelPropertyChanged;
        Screens.Changed += OnScreensChanged;
        ListenForTray();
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
            _channel?.Dispose();
            _channel = null;
            viewModel.Shutdown();
            if (viewModel.IsChangingWatcher)
            {
                e.Cancel = true;
                _ = CloseAfterAsync(viewModel.WatcherChanged);
                return;
            }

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

    private async Task CloseAfterAsync(Task work)
    {
        await work;
        Close();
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

    // Lets the watcher's tray menu bring this window forward.
    private void ListenForTray()
    {
        try
        {
            _channel ??= LocalChannel.TryHost(LayoutStore.DefaultDirectory(), WatcherLauncher.WindowRole, request =>
            {
                if (request != "show")
                    return Task.FromResult("unknown");
                Avalonia.Threading.Dispatcher.UIThread.Post(() =>
                {
                    if (WindowState == WindowState.Minimized)
                        WindowState = WindowState.Normal;
                    Activate();
                });
                return Task.FromResult("ok");
            });
        }
        catch (Exception exception)
        {
            System.Diagnostics.Trace.WriteLine("Could not listen for the tray: " + exception.Message);
        }
    }

    private void OnScreensChanged(object? sender, EventArgs e)
    {
        if (DataContext is MainWindowViewModel viewModel)
            _ = viewModel.ReloadMonitorsAsync(Screens);
    }
}
