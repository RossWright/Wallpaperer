using System.Collections.ObjectModel;
using System.Diagnostics;
using Avalonia.Controls;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using RossWright.MetalInjection;
using SkiaSharp;
using Wallpaperer.Models;
using Wallpaperer.Services;
using Wallpaperer.Watcher;

namespace Wallpaperer.ViewModels;

[Singleton<MainWindowViewModel>]
public partial class MainWindowViewModel : ObservableObject
{
    private readonly IMonitorLayoutSource _monitors;
    private readonly IWallpaperApplier _applier;
    private readonly ThumbnailCache _thumbnails;
    private readonly UiSettingsStore _settings;
    private readonly ICurrentWallpaperSource _wallpapers;
    private readonly IUpdateCheck _updates;
    private readonly IDesktopPreview _preview;
    private readonly PictureCatalogStore? _pictureCatalog;
    private readonly IPictureRoot _pictureRoot;
    private readonly string _wallpaperDirectory;
    private readonly ILayoutMemory? _layouts;
    private List<MonitorDevice> _shownLayout = [];
    private CancellationTokenSource? _previewCancellation;
    private CancellationTokenSource? _scanCancellation;
    private CancellationTokenSource? _applyCancellation;
    private int _layoutGeneration;
    private bool _shuttingDown;
    private bool _applyingFilterSelection;
    private bool _scanning;
    private bool _hasPublished;
    private string? _savedFilterId;
    private string? _savedAspectId;
    private IReadOnlyList<SizeFilterOption> _allResolutions = [];
    private string? _selectionAnchor;
    private bool _loadingSettings = true;
    private readonly List<ImagePlacement> _base = [];
    private readonly List<ImagePlacement> _edits = [];
    private bool _wallpaperDirty;
    private SKBitmap? _composed;
    private string? _composedPath;
    private SKBitmap? _replayUnder;
    private ImagePlacement? _replay;
    private long _replayToken;
    private bool _composeFromReplay;
    private long _lastPaintToken;
    private long _nextToken;
    private uint _backgroundColor = 0xFF000000;
    private bool _openingFilterChosen;
    private bool _refreshingCounts;
    private bool _restoringSizeFilter;
    private bool _countsStale = true;
    private int _scanGeneration;
    private int _backgroundJobs;
    private int _identitySavePending;
    private readonly DebouncedAction _autoApply = new(TimeSpan.FromMilliseconds(500));
    private readonly DebouncedAction _hashSave = new(TimeSpan.FromSeconds(1));
    private bool _hashesDirty;
    private bool _shownCurrentWallpaper;
    private bool _showingCurrentWallpaper;
    private bool _showHidden;
    private string? _showHiddenFor;
    private IReadOnlyList<PictureItemViewModel> _allPictures = [];

    public MainWindowViewModel(
        IMonitorLayoutSource monitors,
        IWallpaperApplier applier,
        ThumbnailCache thumbnails,
        UiSettingsStore settings,
        ICurrentWallpaperSource wallpapers,
        IUpdateCheck? updates = null,
        string? wallpaperDirectory = null,
        IDesktopPreview? preview = null,
        PictureCatalogStore? pictureCatalog = null,
        IPictureRoot? pictureRoot = null,
        ILayoutMemory? layouts = null)
    {
        _layouts = layouts;
        _monitors = monitors;
        _applier = applier;
        _thumbnails = thumbnails;
        _settings = settings;
        _wallpapers = wallpapers;
        _updates = updates ?? NoUpdateCheck.Instance;
        _preview = preview ?? new UnavailableDesktopPreview();
        _pictureCatalog = pictureCatalog;
        _pictureRoot = pictureRoot ?? (OperatingSystem.IsWindows() ? new WindowsPictureRoot() : new LinuxPictureRoot());
        _wallpaperDirectory = wallpaperDirectory ?? WallpaperComposer.DefaultDirectory();
        _savedFilterId = settings.SizeFilterId;
        _savedAspectId = settings.AspectFilterId;
        AutoApply = settings.AutoApply;
        watcherEnabled = layouts?.IsEnabled ?? false;
        trayIconVisible = layouts?.ShowsTrayIcon ?? true;
        showDuplicateImages = !settings.HideDuplicateImages;
        _loadingSettings = false;
        Monitors.CollectionChanged += (_, _) => OnPropertyChanged(nameof(HasMonitors));
    }

    public ThumbnailCache Thumbnails => _thumbnails;

    public ObservableCollection<MonitorViewModel> Monitors { get; } = [];

    public bool HasMonitors => Monitors.Count > 0;

    [ObservableProperty]
    private IReadOnlyList<PictureItemViewModel> pictures = [];

    [ObservableProperty]
    private bool showHiddenLink;

    [ObservableProperty]
    private bool hideHiddenLink;

    [ObservableProperty]
    private IReadOnlyList<AspectFilterOption> aspectFilters = [];

    [ObservableProperty]
    private AspectFilterOption? selectedAspectFilter;

    [ObservableProperty]
    private IReadOnlyList<SizeFilterOption> sizeFilters = [];

    [ObservableProperty]
    private SizeFilterOption? selectedSizeFilter;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(RefreshPicturesCommand))]
    private bool isScanningPictures;

    [ObservableProperty]
    private string status = "Scanning";

    [ObservableProperty]
    private string imageCount = "";

    [ObservableProperty]
    private string imagesFound = "";

    [ObservableProperty]
    private string imagesHidden = "";

    [ObservableProperty]
    private string imagesDuplicates = "";

    public bool HasStatus => !string.IsNullOrWhiteSpace(Status);

    public bool ShowLayoutWarning => HasLayoutWarning && !HasStatus;

    partial void OnStatusChanged(string value)
    {
        OnPropertyChanged(nameof(HasStatus));
        OnPropertyChanged(nameof(ShowLayoutWarning));
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasLayoutWarning))]
    [NotifyPropertyChangedFor(nameof(ShowLayoutWarning))]
    private string? layoutWarning;

    public bool HasLayoutWarning => !string.IsNullOrWhiteSpace(LayoutWarning);

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ApplyCommand))]
    [NotifyCanExecuteChangedFor(nameof(PreviewCommand))]
    private bool isApplying;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ApplyCommand))]
    [NotifyCanExecuteChangedFor(nameof(PreviewCommand))]
    private bool isPreviewing;

    [ObservableProperty]
    private bool isSettingWallpaper;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ApplyCommand))]
    private bool autoApply;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(UpdateCommand))]
    private bool updateAvailable;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(UpdateCommand))]
    private bool isUpdating;

    [ObservableProperty]
    private string updateButtonLabel = "Update available";

    public event EventHandler? ApplyFinished;

    public bool CanUseWatcher => _layouts is not null;

    public bool ShowTrayIconSetting => CanUseWatcher && WatcherEnabled;

    public string WatcherLabel => "Keep per-monitor wallpapers";

    public string TrayIconLabel => OperatingSystem.IsWindows() ? "Show tray icon" : "Show top bar icon";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowTrayIconSetting))]
    private bool watcherEnabled;

    [ObservableProperty]
    private bool trayIconVisible = true;

    [ObservableProperty]
    private bool showDuplicateImages;

    [ObservableProperty]
    private bool showingHiddenImages;

    [ObservableProperty]
    private bool hasHiddenImages;

    private Task _watcherChange = Task.CompletedTask;
    private Task _iconChange = Task.CompletedTask;

    public bool IsChangingWatcher => !_watcherChange.IsCompleted || !_iconChange.IsCompleted;

    public Task WatcherChanged => Task.WhenAll(_watcherChange, _iconChange);

    [RelayCommand]
    private Task ToggleWatcherAsync() => _watcherChange = ChangeWatcherAsync();

    [RelayCommand]
    private Task ToggleTrayIconAsync() => _iconChange = ChangeTrayIconAsync();

    [RelayCommand]
    public void ToggleDuplicateImages()
    {
        _settings.HideDuplicateImages = !_settings.HideDuplicateImages;
        _settings.Save();
        ShowDuplicateImages = !_settings.HideDuplicateImages;
        ApplyFilter();
    }

    [RelayCommand]
    private void ToggleHiddenImages()
    {
        if (ShowingHiddenImages)
            HideHiddenImages();
        else
            ShowHiddenImages();
    }

    private async Task ChangeWatcherAsync()
    {
        if (_layouts is null || _shuttingDown)
            return;

        var enable = !WatcherEnabled;
        WatcherEnabled = enable;
        try
        {
            if (enable)
                await WaitUntilAppliedAsync();
            var ready = await _layouts.SetEnabledAsync(enable, Devices());
            if (_shuttingDown)
                return;
            if (!enable)
                Status = $"{WatcherLabel} is off.";
            else if (ready)
                Status = $"{WatcherLabel} is on. Each monitor keeps its wallpaper when the layout changes.";
            else
                Status = $"{WatcherLabel} is on. Apply a wallpaper to start keeping it with these monitors.";
        }
        catch (Exception exception)
        {
            WatcherEnabled = _layouts.IsEnabled;
            if (!_shuttingDown)
                Status = $"Could not turn {WatcherLabel} {(enable ? "on" : "off")}: {exception.Message}";
        }
    }

    private async Task ChangeTrayIconAsync()
    {
        if (_layouts is null || _shuttingDown)
            return;

        var show = !TrayIconVisible;
        TrayIconVisible = show;
        try
        {
            await _layouts.SetTrayIconVisibleAsync(show);
        }
        catch (Exception exception)
        {
            TrayIconVisible = _layouts.ShowsTrayIcon;
            if (!_shuttingDown)
                Status = $"Could not change {TrayIconLabel}: {exception.Message}";
        }
    }

    public async Task StartAsync(Screens screens)
    {
        _scanCancellation = new CancellationTokenSource();
        BeginBackgroundWork();
        try
        {
            _ = CheckForUpdateAsync();
            await ReloadMonitorsAsync(screens);
            await ShowCachedPicturesAsync();
            await ScanAsync(_scanCancellation.Token);
        }
        finally
        {
            EndBackgroundWork();
        }
    }

    public async Task CheckForUpdateAsync()
    {
        try
        {
            var available = await _updates.CheckAsync(CancellationToken.None);
            if (_shuttingDown || !available)
                return;

            UpdateAvailable = true;
        }
        catch (Exception exception)
        {
            Trace.WriteLine("Update check failed: " + exception.Message);
        }
    }

    public Task ReloadMonitorsAsync(Screens? screens)
    {
        var generation = Interlocked.Increment(ref _layoutGeneration);
        return LoadMonitorsAsync(screens, generation);
    }

    public void Shutdown()
    {
        _shuttingDown = true;
        _autoApply.Cancel();
        _hashSave.Cancel();
        if (_hashesDirty)
            SavePictureCatalog();
        _previewCancellation?.Cancel();
        if (IsPreviewing)
            _ = _preview.RestoreAsync();
        _scanCancellation?.Cancel();
        if (!IsSettingWallpaper)
            _applyCancellation?.Cancel();
        if (!IsApplying)
        {
            var composed = _composed;
            var replay = _replayUnder;
            _composed = null;
            _replayUnder = null;
            composed?.Dispose();
            if (!ReferenceEquals(replay, composed))
                replay?.Dispose();
        }
    }

    public void ArrangeMonitors(double panelWidth, double panelHeight)
    {
        var arranged = MonitorArrangementLayout.Arrange(
            Monitors.Select(monitor => monitor.Device).ToList(),
            panelWidth,
            panelHeight,
            margin: 12);
        var byConnector = arranged.ToDictionary(monitor => monitor.Connector);
        foreach (var monitor in Monitors)
        {
            if (byConnector.TryGetValue(monitor.Device.Connector, out var rect))
            {
                const double gap = 2;
                monitor.SetViewRect(
                    rect.X + gap / 2,
                    rect.Y + gap / 2,
                    Math.Max(1, rect.Width - gap),
                    Math.Max(1, rect.Height - gap));
            }
        }
    }

    public void SelectOnly(string connector)
    {
        _selectionAnchor = connector;
        ApplySelection(MonitorSelection.Fill(Devices(), [connector]));
    }

    public void ExtendSelection(string connector)
    {
        var seeds = Monitors.Where(monitor => monitor.IsSelected).Select(monitor => monitor.Device.Connector).ToList();
        if (!seeds.Contains(connector))
            seeds.Add(connector);

        if (seeds.Count == 0)
        {
            SelectOnly(connector);
            return;
        }

        _selectionAnchor = seeds[0];
        ApplySelection(MonitorSelection.Fill(Devices(), seeds));
    }

    public void ClearSelection()
    {
        _selectionAnchor = null;
        ApplySelection([]);
    }

    public void SelectRange(string fromConnector, string toConnector)
    {
        _selectionAnchor = fromConnector;
        ApplySelection(MonitorSelection.Fill(Devices(), [fromConnector, toConnector]));
    }

    public void SelectConnectors(IReadOnlyList<string> connectors)
    {
        if (connectors.Count == 0)
        {
            ClearSelection();
            return;
        }

        _selectionAnchor = connectors[0];
        ApplySelection(connectors);
    }

    public Task AssignSelectionAsync(string path)
    {
        var selected = Monitors.Where(item => item.IsSelected).ToList();
        if (selected.Count == 0)
        {
            Status = "Select a monitor first.";
            return Task.CompletedTask;
        }

        return AssignImageAsync(path, selected);
    }

    public Task AssignAsync(MonitorViewModel monitor, string path) =>
        AssignImageAsync(path, DropTargets(Monitors, monitor));

    internal static IReadOnlyList<MonitorViewModel> DropTargets(
        IReadOnlyList<MonitorViewModel> monitors,
        MonitorViewModel drop)
    {
        var selected = monitors.Where(monitor => monitor.IsSelected).ToList();
        return selected.Contains(drop) ? selected : [drop];
    }

    private async Task AssignImageAsync(string path, IReadOnlyList<MonitorViewModel> targets)
    {
        if (!PictureLibrary.IsSupportedImage(path))
        {
            Status = $"Ignored {Path.GetFileName(path)}.";
            return;
        }

        if (!File.Exists(path))
        {
            Status = $"Could not read {path}.";
            return;
        }

        await ApplyImageAsync(path, targets);
    }

    [RelayCommand(CanExecute = nameof(CanApply))]
    private async Task ApplyAsync()
    {
        _autoApply.Cancel();
        _applyCancellation?.Cancel();
        _applyCancellation = new CancellationTokenSource();
        var cancellation = _applyCancellation.Token;
        IsApplying = true;
        try
        {
            var baked = _edits.ToArray();
            if (baked.Length == 0 && (_base.Count == 0 || (_composed is not null && SameComposedBase())))
            {
                _wallpaperDirty = false;
                return;
            }

            Status = "Composing wallpaper…";
            var devices = Monitors.Select(monitor => monitor.Device).ToList();
            var fromReplay = _composeFromReplay && _replayUnder is not null;
            var underlay = fromReplay ? _replayUnder : (_composed is not null && SameComposedBase() ? _composed : null);
            var lastToken = _lastPaintToken;
            var directory = _wallpaperDirectory;
            (SKBitmap Bitmap, WallpaperHistory.WallpaperCommit Saved, SKBitmap? Under)? pending = null;

            try
            {
                pending = await Task.Run(() =>
                {
                    SKBitmap? bitmap = null;
                    SKBitmap? replayUnder = null;
                    try
                    {
                        if (underlay is not null)
                            bitmap = WallpaperComposer.PaintOn(underlay, devices, baked, cancellation);
                        bitmap ??= WallpaperComposer.Render(devices, BasePlus(baked), cancellation);
                        var last = baked.LastOrDefault(item => item.Token == lastToken);
                        if (last is not null)
                        {
                            var older = baked.Where(item => item.Token != last.Token).ToArray();
                            if (older.Length == 0 && underlay is not null && baked.Length == 1)
                                replayUnder = underlay.Copy();
                            else if (underlay is not null)
                                replayUnder = WallpaperComposer.PaintOn(underlay, devices, older, cancellation);
                            else
                                replayUnder = WallpaperComposer.Render(devices, BasePlus(older), cancellation);
                        }

                        cancellation.ThrowIfCancellationRequested();
                        return (bitmap, WallpaperHistory.Prepare(bitmap, directory), replayUnder);
                    }
                    catch
                    {
                        bitmap?.Dispose();
                        replayUnder?.Dispose();
                        throw;
                    }
                }, cancellation);

                IsSettingWallpaper = true;
                Status = "Setting wallpaper…";
                await _applier.ApplyAsync(pending.Value.Saved.Path, CancellationToken.None);
                if (_layouts is not null)
                    await _layouts.RememberAsync(devices, pending.Value.Saved.Path);
                WallpaperHistory.Commit(pending.Value.Saved.Replace);
                AdoptSavedWallpaper(pending.Value.Saved);
                cancellation.ThrowIfCancellationRequested();
                var lastPaint = baked.LastOrDefault(item => item.Token == lastToken);
                if (pending.Value.Under is not null && lastPaint is not null)
                {
                    if (!ReferenceEquals(_replayUnder, pending.Value.Under))
                        _replayUnder?.Dispose();
                    _replayUnder = pending.Value.Under;
                    _replay = lastPaint;
                    _replayToken = lastPaint.Token;
                    pending = (pending.Value.Bitmap, pending.Value.Saved, null);
                }

                _composeFromReplay = false;
                FoldIntoBase(pending.Value.Bitmap, pending.Value.Saved.Path, baked);
                pending = null;
                _wallpaperDirty = _edits.Count > 0;
                Status = $"Applied {_composedPath}";
            }
            catch
            {
                if (pending is not null && !ReferenceEquals(pending.Value.Bitmap, _composed))
                    pending.Value.Bitmap.Dispose();
                if (pending?.Under is not null && !ReferenceEquals(pending.Value.Under, _replayUnder))
                    pending.Value.Under.Dispose();
                throw;
            }
        }
        catch (OperationCanceledException)
        {
            Status = "Apply cancelled.";
        }
        catch (Exception exception)
        {
            Status = exception.Message;
        }
        finally
        {
            IsApplying = false;
            IsSettingWallpaper = false;
            ApplyCommand.NotifyCanExecuteChanged();
            ApplyFinished?.Invoke(this, EventArgs.Empty);
        }
    }

    private bool HasAssignment() => Monitors.Any(monitor => monitor.HasImage);

    private bool CanApply() =>
        !AutoApply && !IsApplying && !IsPreviewing && (HasAssignment() || (_wallpaperDirty && _base.Count > 0));

    [RelayCommand(CanExecute = nameof(CanPreview))]
    private async Task PreviewAsync()
    {
        if (_shuttingDown)
            return;

        _previewCancellation?.Cancel();
        _previewCancellation = new CancellationTokenSource();
        var cancellation = _previewCancellation.Token;
        IsPreviewing = true;
        _autoApply.Cancel();
        try
        {
            await WaitUntilAppliedAsync();
            if (_shuttingDown || cancellation.IsCancellationRequested)
                return;

            if (_wallpaperDirty || _edits.Count > 0)
                await ApplyAsync();

            if (_shuttingDown || cancellation.IsCancellationRequested || _wallpaperDirty || IsApplying)
                return;

            var previous = Status;
            const string hidden = "Windows are hidden. Press a key or click to bring them back.";
            Status = hidden;
            await _preview.ShowUntilDismissedAsync(cancellation);
            if (!_shuttingDown && Status == hidden)
                Status = previous;
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception exception)
        {
            if (!_shuttingDown)
                Status = exception.Message;
        }
        finally
        {
            IsPreviewing = false;
        }
    }

    private bool CanPreview() => !IsPreviewing && !IsApplying && !_shuttingDown;

    private async Task WaitUntilAppliedAsync()
    {
        while (IsApplying && !_shuttingDown)
        {
            var finished = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            void OnFinished(object? sender, EventArgs e)
            {
                ApplyFinished -= OnFinished;
                finished.TrySetResult();
            }

            ApplyFinished += OnFinished;
            if (!IsApplying)
            {
                ApplyFinished -= OnFinished;
                break;
            }

            await finished.Task;
        }
    }

    private async Task LoadMonitorsAsync(Screens? screens, int generation)
    {
        var layout = await _monitors.LoadAsync(screens, _settings.MonitorDiscovery, CancellationToken.None);
        var devices = layout.Devices;
        var warning = layout.Warning;

        if (generation != _layoutGeneration || _shuttingDown)
            return;

        if (_layouts is not null && devices.Count > 0)
        {
            if (_shownLayout.Count > 0 && !SameLayout(_shownLayout, devices) && _layouts.IsEnabled)
            {
                _autoApply.Cancel();
                if (!IsSettingWallpaper)
                    CancelCompose();
                await WaitUntilAppliedAsync();
                await _layouts.SyncAsync();
                if (generation != _layoutGeneration || _shuttingDown)
                    return;
                ForgetLayoutState();
            }

            _shownLayout = devices.ToList();
        }

        var previous = Monitors.ToDictionary(monitor => monitor.Device.Connector);
        var next = new List<MonitorViewModel>();
        foreach (var device in devices)
        {
            if (previous.TryGetValue(device.Connector, out var existing))
            {
                existing.UpdateDevice(device);
                next.Add(existing);
                previous.Remove(device.Connector);
            }
            else
            {
                next.Add(new MonitorViewModel(device, OnMonitorChanged));
            }
        }

        foreach (var removed in previous.Values)
            removed.DisposePreview();

        Monitors.Clear();
        foreach (var monitor in next)
            Monitors.Add(monitor);

        var seeds = Monitors.Where(monitor => monitor.IsSelected).Select(monitor => monitor.Device.Connector).ToList();
        if (seeds.Count == 0)
            seeds.AddRange(Monitors.Select(monitor => monitor.Device.Connector));
        if (seeds.Count > 0)
            ApplySelection(MonitorSelection.Fill(devices, seeds));

        LayoutWarning = warning;
        if (devices.Count == 0)
            Status = "No monitors detected.";

        RefreshSizeFilters();
        SyncFilterToSelection();
        _showingCurrentWallpaper = true;
        try
        {
            await ShowCurrentWallpapersAsync();
            await RefreshSpanPreviewsAsync();
        }
        finally
        {
            _showingCurrentWallpaper = false;
        }

        ApplyCommand.NotifyCanExecuteChanged();
    }

    private static bool SameLayout(IReadOnlyList<MonitorDevice> a, IReadOnlyList<MonitorDevice> b) =>
        a.Count == b.Count && a.All(m => b.Any(n => n.Connector == m.Connector
            && n.X == m.X && n.Y == m.Y && n.Width == m.Width && n.Height == m.Height && n.Scale == m.Scale));

    // Edits and the composed image belong to the previous layout.
    private void ForgetLayoutState()
    {
        _autoApply.Cancel();
        _base.Clear();
        _edits.Clear();
        _wallpaperDirty = false;
        if (!ReferenceEquals(_replayUnder, _composed))
            _replayUnder?.Dispose();
        _composed?.Dispose();
        _composed = null;
        _composedPath = null;
        _replayUnder = null;
        _replay = null;
        _replayToken = 0;
        _composeFromReplay = false;
        _lastPaintToken = 0;
        _shownCurrentWallpaper = false;
        if (Status.StartsWith("Applied ", StringComparison.Ordinal) || Status.StartsWith("Assigned ", StringComparison.Ordinal))
            Status = "";
        foreach (var monitor in Monitors)
            monitor.DisposePreview();
    }

    [RelayCommand(CanExecute = nameof(CanRefreshPictures))]
    private async Task RefreshPicturesAsync()
    {
        _scanCancellation?.Cancel();
        _scanCancellation = new CancellationTokenSource();
        await ScanAsync(_scanCancellation.Token);
    }

    private bool CanRefreshPictures() => !IsScanningPictures;

    private async Task ScanAsync(CancellationToken cancellationToken)
    {
        var generation = Interlocked.Increment(ref _scanGeneration);
        IsScanningPictures = true;
        _scanning = true;
        BeginBackgroundWork();
        var home = _pictureRoot.Directory();
        var found = new List<PictureRecord>();
        try
        {
            await Task.Run(() =>
            {
                var previous = new Dictionary<string, PictureRecord>(StringComparer.Ordinal);
                if (_pictureCatalog is not null)
                {
                    foreach (var picture in _pictureCatalog.Load())
                        previous[picture.Path] = picture;
                }

                foreach (var path in PictureLibrary.Enumerate(home, cancellationToken))
                {
                    FileInfo info;
                    try
                    {
                        info = new FileInfo(path);
                        if (!info.Exists)
                            continue;
                    }
                    catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
                    {
                        continue;
                    }

                    var pixels = ImageDimensions.TryRead(path);
                    previous.TryGetValue(path, out var cached);
                    var hash = ImageHash.Reuse(cached, info.Length, info.LastWriteTimeUtc);
                    var visual = cached is not null
                        && cached.Length == info.Length
                        && cached.LastWriteTimeUtc == info.LastWriteTimeUtc
                        && !string.IsNullOrEmpty(cached.VisualHash)
                        ? cached.VisualHash
                        : null;
                    found.Add(new PictureRecord(path, info.LastWriteTimeUtc, pixels?.Width, pixels?.Height, info.Length, hash, visual));
                }
                found.Sort(static (left, right) => PictureRecord.CompareNewest(left, right));
            }, cancellationToken);

            if (generation != _scanGeneration || cancellationToken.IsCancellationRequested)
                return;

            await Dispatcher.UIThread.InvokeAsync(() => KeepHashesLearnedWhileScanning(found));

            List<PictureRecord> merged = found;
            await Task.Run(() =>
            {
                merged = WallpaperHistory.Include(found, _wallpaperDirectory);
                _pictureCatalog?.Save(merged);
                _thumbnails.DeleteExcept(merged, ThumbnailCache.MaxEdge);
            }, cancellationToken);

            if (generation != _scanGeneration || cancellationToken.IsCancellationRequested)
                return;

            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                if (generation != _scanGeneration || _shuttingDown)
                    return;

                PublishPictures(merged);
            });
        }
        catch (OperationCanceledException)
        {
            // A newer scan replaced this one, or the window closed.
        }
        catch (Exception exception)
        {
            if (generation == _scanGeneration && !_shuttingDown)
            {
                _scanning = false;
                IsScanningPictures = false;
                Status = exception.Message;
            }
        }
        finally
        {
            EndBackgroundWork();
        }
    }

    private void BeginBackgroundWork()
    {
        if (Interlocked.Increment(ref _backgroundJobs) == 1)
            ShowScanningStatus();
    }

    private void EndBackgroundWork()
    {
        var remaining = Interlocked.Decrement(ref _backgroundJobs);
        if (remaining < 0)
        {
            Interlocked.Exchange(ref _backgroundJobs, 0);
            remaining = 0;
        }

        if (remaining == 0)
            ClearScanningStatus();
    }

    private void ShowScanningStatus()
    {
        void Apply()
        {
            if (_backgroundJobs > 0)
                Status = "Scanning";
        }

        if (Dispatcher.UIThread.CheckAccess())
            Apply();
        else
            Dispatcher.UIThread.Post(Apply);
    }

    private void ClearScanningStatus()
    {
        void Apply()
        {
            if (_backgroundJobs == 0 && Status == "Scanning")
                Status = "";
        }

        if (Dispatcher.UIThread.CheckAccess())
            Apply();
        else
            Dispatcher.UIThread.Post(Apply);
    }

    private async Task ShowCachedPicturesAsync()
    {
        if (_pictureCatalog is null || _shuttingDown)
            return;

        var directory = _wallpaperDirectory;
        var merged = await Task.Run(() => WallpaperHistory.Include(_pictureCatalog.Load(), directory));
        if (merged.Count == 0 || _shuttingDown)
            return;

        PublishPictures(merged);
    }

    public void RememberPictureIdentity(PictureItemViewModel picture, string? contentHash, string? visualHash)
    {
        if (_shuttingDown)
            return;

        var next = picture.Record;
        if (!string.IsNullOrEmpty(contentHash) && next.ContentHash != contentHash)
            next = next with { ContentHash = contentHash };
        if (!string.IsNullOrEmpty(visualHash) && next.VisualHash != visualHash)
            next = next with { VisualHash = visualHash };
        if (ReferenceEquals(next, picture.Record))
            return;

        var listed = false;
        foreach (var item in _allPictures)
        {
            if (!ReferenceEquals(item, picture))
                continue;
            listed = true;
            break;
        }

        if (!listed)
            return;

        picture.ReplaceRecord(next);
        _hashesDirty = true;
        if (Interlocked.Exchange(ref _identitySavePending, 1) == 0)
            BeginBackgroundWork();
        _hashSave.Schedule(FinishIdentitySaveAsync);
    }

    private async Task FinishIdentitySaveAsync()
    {
        try
        {
            await SaveHashesAsync();
        }
        finally
        {
            if (Interlocked.Exchange(ref _identitySavePending, 0) == 1)
                EndBackgroundWork();
        }
    }

    private Task SaveHashesAsync() =>
        Dispatcher.UIThread.InvokeAsync(() =>
        {
            if (_shuttingDown)
                return;

            SavePictureCatalog();
            ApplyFilter();
        }).GetTask();

    private void SavePictureCatalog()
    {
        if (_pictureCatalog is null)
            return;

        _pictureCatalog.Save(_allPictures.Select(item => item.Record).ToArray());
        _hashesDirty = false;
    }

    private void KeepHashesLearnedWhileScanning(List<PictureRecord> found)
    {
        var learned = new Dictionary<string, PictureRecord>(StringComparer.Ordinal);
        foreach (var picture in _allPictures)
        {
            if (!string.IsNullOrEmpty(picture.Record.ContentHash) || !string.IsNullOrEmpty(picture.Record.VisualHash))
                learned[picture.Path] = picture.Record;
        }

        for (var index = 0; index < found.Count; index++)
        {
            var picture = found[index];
            if (!learned.TryGetValue(picture.Path, out var previous)
                || previous.Length != picture.Length
                || previous.LastWriteTimeUtc != picture.LastWriteTimeUtc)
                continue;

            var content = string.IsNullOrEmpty(picture.ContentHash) ? previous.ContentHash : picture.ContentHash;
            var visual = string.IsNullOrEmpty(picture.VisualHash) ? previous.VisualHash : picture.VisualHash;
            if (content == picture.ContentHash && visual == picture.VisualHash)
                continue;

            found[index] = picture with { ContentHash = content, VisualHash = visual };
        }
    }

    private void PublishPictures(IReadOnlyList<PictureRecord> records)
    {
        var catalog = records.Select(record => new PictureItemViewModel(record)).ToArray();
        foreach (var picture in _allPictures)
            picture.ReleaseThumbnail();

        _allPictures = catalog;
        UpdateThumbnailEmphasis();
        _countsStale = true;
        _scanning = false;
        _hasPublished = true;
        IsScanningPictures = false;
        ApplyFilter();
    }

    private void RefreshSizeFilters()
    {
        var devices = Monitors.Select(monitor => monitor.Device).ToList();
        var resolutions = SizeFilterCatalog.Build(devices);
        var aspects = SizeFilterCatalog.BuildAspects(devices);
        var opening = !_openingFilterChosen;
        if (!opening && SameFilterIds(resolutions, _allResolutions) && SameAspectIds(aspects, AspectFilters))
            return;

        var savedAspect = opening ? null : _savedAspectId;
        var savedSize = opening ? null : _savedFilterId;
        _openingFilterChosen = true;
        var aspect = aspects.FirstOrDefault(option => option.Id == savedAspect)
            ?? aspects.First(option => option.Id == SizeFilterCatalog.DefaultAspectId(devices, aspects));
        var sized = SizeFilterCatalog.ForAspect(resolutions, aspect);
        var selected = SizeFilterCatalog.Select(sized, savedSize, devices);
        if (opening)
        {
            _savedAspectId = aspect.Id;
            _savedFilterId = selected.Id;
        }

        _allResolutions = resolutions;
        _countsStale = true;
        _applyingFilterSelection = true;
        AspectFilters = aspects;
        SelectedAspectFilter = aspect;
        SizeFilters = sized;
        SelectedSizeFilter = selected;
        _applyingFilterSelection = false;
    }

    partial void OnSelectedAspectFilterChanged(AspectFilterOption? value)
    {
        if (_refreshingCounts || _applyingFilterSelection)
            return;

        if (value is null)
        {
            if (AspectFilters.Count == 0)
                return;

            _applyingFilterSelection = true;
            SelectedAspectFilter = AspectFilters.FirstOrDefault(option => option.Id == _savedAspectId) ?? AspectFilters[0];
            _applyingFilterSelection = false;
            return;
        }

        _savedAspectId = value.Id;
        _settings.AspectFilterId = value.Id;
        _settings.Save();
        ApplyAspect(value);
    }

    private void ApplyAspect(AspectFilterOption aspect)
    {
        var resolutions = SizeFilterCatalog.ForAspect(_allResolutions, aspect);
        var any = resolutions.First(option => option.Id == SizeFilterCatalog.AnyId);
        _savedFilterId = any.Id;
        _settings.SizeFilterId = any.Id;
        _settings.Save();
        _countsStale = true;
        _applyingFilterSelection = true;
        SizeFilters = resolutions;
        SelectedSizeFilter = any;
        _applyingFilterSelection = false;
        ApplyFilter();
        var listed = SizeFilters.FirstOrDefault(option => option.Id == SizeFilterCatalog.AnyId);
        if (listed is not null && !ReferenceEquals(SelectedSizeFilter, listed))
        {
            _applyingFilterSelection = true;
            SelectedSizeFilter = listed;
            _applyingFilterSelection = false;
        }
    }

    partial void OnSelectedSizeFilterChanged(SizeFilterOption? value)
    {
        if (_refreshingCounts || _restoringSizeFilter)
            return;

        if (value is null)
        {
            if (SizeFilters.Count == 0)
                return;

            var devices = Monitors.Select(monitor => monitor.Device).ToList();
            var chosen = Monitors.Where(monitor => monitor.IsSelected).Select(monitor => monitor.Device).ToList();
            var restore = SizeFilters.FirstOrDefault(option => option.Id == _savedFilterId)
                ?? SizeFilterCatalog.MatchSelection(SizeFilters, chosen)
                ?? SizeFilterCatalog.Select(SizeFilters, _savedFilterId, devices);
            var applying = _applyingFilterSelection;
            _restoringSizeFilter = true;
            _applyingFilterSelection = true;
            SelectedSizeFilter = restore;
            _applyingFilterSelection = applying;
            _restoringSizeFilter = false;
            if (!applying)
                ApplyFilter();
            return;
        }

        if (_applyingFilterSelection)
        {
            ApplyFilter();
            return;
        }

        _savedFilterId = value.Id;
        _settings.SizeFilterId = value.Id;
        _settings.Save();
        ApplyFilter();
    }

    public void MoveImageToTop(PictureItemViewModel picture)
    {
        PictureLibraryOrganization.MoveImageToTop(
            _settings.Pins,
            _settings.HiddenImages,
            _settings.HiddenFolders,
            _settings.ShownImages,
            picture.Path);
        _settings.Save();
        NoteLibraryChange(countsChanged: true);
    }

    public void MoveFolderToTop(string folder)
    {
        PictureLibraryOrganization.PinFolder(
            _settings.Pins,
            _settings.HiddenImages,
            _settings.HiddenFolders,
            _settings.ShownImages,
            folder,
            _allPictures.Select(item => item.Path));
        _settings.Save();
        NoteLibraryChange(countsChanged: true);
    }

    public void HideImage(PictureItemViewModel picture)
    {
        if (IsSavedWallpaper(picture.Path))
            return;

        PictureLibraryOrganization.HideImage(
            _settings.Pins,
            _settings.HiddenImages,
            _settings.ShownImages,
            picture.Path);
        _settings.Save();
        NoteLibraryChange(countsChanged: true);
    }

    public void HideFolder(string folder)
    {
        if (IsWallpaperFolder(folder))
            return;

        PictureLibraryOrganization.HideFolder(
            _settings.Pins,
            _settings.HiddenImages,
            _settings.HiddenFolders,
            _settings.ShownImages,
            folder);
        _settings.Save();
        NoteLibraryChange(countsChanged: true);
        Status = $"Hid {PictureLibraryOrganization.DisplayFolder(folder)}.";
    }

    public void ShowImage(PictureItemViewModel picture)
    {
        PictureLibraryOrganization.ShowImage(
            _settings.HiddenImages,
            _settings.HiddenFolders,
            _settings.ShownImages,
            picture.Path);
        _settings.Save();
        NoteLibraryChange(countsChanged: true);
    }

    public void ShowFolder(string folder)
    {
        PictureLibraryOrganization.ShowFolder(_settings.HiddenFolders, folder);
        _settings.Save();
        NoteLibraryChange(countsChanged: true);
    }

    public bool IsSavedWallpaper(string path) => WallpaperHistory.IsSavedWallpaper(path, _wallpaperDirectory);

    public bool IsPictureHidden(string path) =>
        !IsSavedWallpaper(path)
        && PictureLibraryOrganization.IsHidden(path, _settings.HiddenImages, _settings.HiddenFolders, _settings.ShownImages);

    private bool IsLibraryHidden(PictureVisibility visibility, string path) =>
        !IsSavedWallpaper(path) && visibility.IsHidden(path);

    private bool IsWallpaperFolder(string folder)
    {
        try
        {
            return string.Equals(
                PictureLibraryOrganization.Normalize(folder),
                PictureLibraryOrganization.Normalize(_wallpaperDirectory),
                StringComparison.Ordinal);
        }
        catch (Exception exception) when (exception is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return false;
        }
    }

    public IReadOnlyList<string> HiddenFoldersCovering(string path) =>
        PictureLibraryOrganization.HiddenAncestors(path, _settings.HiddenFolders);

    public IReadOnlyList<IgnoredFolder> IgnoredFolders() =>
        _settings.HiddenFolders
            .Select(folder => new IgnoredFolder(
                folder,
                PictureLibraryOrganization.DisplayFolder(folder),
                _allPictures.Count(picture =>
                    PictureLibraryOrganization.IsCoveredByHiddenFolder(picture.Path, [folder])
                    && IsPictureHidden(picture.Path))))
            .OrderBy(folder => folder.Label, StringComparer.OrdinalIgnoreCase)
            .ToList();

    public void ShowHiddenImages()
    {
        _showHidden = true;
        _showHiddenFor = FilterKey();
        ApplyFilter();
    }

    public void HideHiddenImages()
    {
        _showHidden = false;
        _showHiddenFor = null;
        ApplyFilter();
    }

    private void NoteLibraryChange(bool countsChanged)
    {
        if (countsChanged)
            _countsStale = true;
        ApplyFilter();
    }

    private void ApplyFilter()
    {
        var visibility = new PictureVisibility(_settings.HiddenImages, _settings.HiddenFolders, _settings.ShownImages);
        foreach (var picture in _allPictures)
            picture.IsHidden = IsLibraryHidden(visibility, picture.Path);

        var aspect = SelectedAspectFilter;
        var filter = SelectedSizeFilter;
        var filterKey = FilterKey();
        if (_showHidden && _showHiddenFor != filterKey)
        {
            _showHidden = false;
            _showHiddenFor = null;
        }

        var filtered = _allPictures.Where(picture =>
            (aspect is null || aspect.Matches(picture.Record.PixelWidth, picture.Record.PixelHeight))
            && (filter is null || filter.Matches(picture.Record.PixelWidth, picture.Record.PixelHeight))).ToArray();
        var byPath = filtered.ToDictionary(picture => PictureLibraryOrganization.Normalize(picture.Path));
        var savedWallpapers = byPath.Keys
            .Where(path => WallpaperHistory.IsSavedWallpaper(path, _wallpaperDirectory))
            .ToHashSet(StringComparer.Ordinal);
        var arranged = PictureLibraryOrganization.Arrange(
            filtered.Select(picture => picture.Path).ToArray(),
            _settings.Pins,
            _settings.HiddenImages,
            _settings.HiddenFolders,
            _settings.ShownImages,
            _showHidden,
            savedWallpapers);
        var visiblePaths = VisibleAfterDuplicates(arranged.Paths, byPath);
        var next = visiblePaths.Select(path => byPath[PictureLibraryOrganization.Normalize(path)]).ToArray();
        var showHiddenLink = !_showHidden && arranged.HiddenCount > 0;
        var hideHiddenLink = _showHidden && arranged.HiddenCount > 0;
        if (ShowHiddenLink != showHiddenLink)
            ShowHiddenLink = showHiddenLink;
        if (HideHiddenLink != hideHiddenLink)
            HideHiddenLink = hideHiddenLink;
        HasHiddenImages = arranged.HiddenCount > 0;
        ShowingHiddenImages = _showHidden && HasHiddenImages;
        if (!SamePictures(Pictures, next))
            Pictures = next;

        if (_countsStale)
            PublishFilterCounts();
        if (!_hasPublished || _scanning)
            return;

        PublishLibraryStatus();
        if (_backgroundJobs == 0 && Status == "Scanning")
            Status = "";
    }

    private string FilterKey() => $"{SelectedAspectFilter?.Id}|{SelectedSizeFilter?.Id}";

    private void PublishLibraryStatus()
    {
        var visibility = new PictureVisibility(_settings.HiddenImages, _settings.HiddenFolders, _settings.ShownImages);
        var hidden = 0;
        foreach (var picture in _allPictures)
        {
            if (IsLibraryHidden(visibility, picture.Path))
                hidden++;
        }

        var copies = DuplicateCopyCounts(visibility);
        var shown = _allPictures.Count - hidden - copies.Wallpapers - (_settings.HideDuplicateImages ? copies.Pictures : 0);
        ImageCount = shown == 1 ? "1 image" : $"{Count(shown)} images";
        ImagesFound = Count(_allPictures.Count);
        ImagesHidden = Count(hidden);
        ImagesDuplicates = Count(copies.Wallpapers + copies.Pictures);
    }

    private static string Count(int value) => value.ToString("#,##0", System.Globalization.CultureInfo.InvariantCulture);

    private IReadOnlyList<string> VisibleAfterDuplicates(
        IReadOnlyList<string> arranged,
        Dictionary<string, PictureItemViewModel> byPath)
    {
        var wallpapers = new List<DuplicateCandidate>();
        var pictures = new List<DuplicateCandidate>();
        foreach (var path in arranged)
        {
            var picture = byPath[PictureLibraryOrganization.Normalize(path)];
            var candidate = Candidate(picture);
            if (WallpaperHistory.IsSavedWallpaper(picture.Path, _wallpaperDirectory))
                wallpapers.Add(candidate);
            else
                pictures.Add(candidate);
        }

        var keep = PictureLibraryOrganization.HideDuplicateCopies(wallpapers, keepNewest: true)
            .Select(PictureLibraryOrganization.Normalize)
            .ToHashSet(StringComparer.Ordinal);
        var others = _settings.HideDuplicateImages
            ? PictureLibraryOrganization.HideDuplicateCopies(pictures)
            : pictures.Select(picture => picture.Path);
        foreach (var path in others)
            keep.Add(PictureLibraryOrganization.Normalize(path));

        return arranged.Where(path => keep.Contains(PictureLibraryOrganization.Normalize(path))).ToArray();
    }

    private (int Wallpapers, int Pictures) DuplicateCopyCounts(PictureVisibility visibility)
    {
        var wallpapers = new List<DuplicateCandidate>();
        var pictures = new List<DuplicateCandidate>();
        foreach (var picture in _allPictures)
        {
            if (IsLibraryHidden(visibility, picture.Path))
                continue;

            var candidate = Candidate(picture);
            if (WallpaperHistory.IsSavedWallpaper(picture.Path, _wallpaperDirectory))
                wallpapers.Add(candidate);
            else
                pictures.Add(candidate);
        }

        var wallpaperCopies = wallpapers.Count - PictureLibraryOrganization.HideDuplicateCopies(wallpapers, keepNewest: true).Count;
        var pictureCopies = pictures.Count - PictureLibraryOrganization.HideDuplicateCopies(pictures).Count;
        return (wallpaperCopies, pictureCopies);
    }

    private void AdoptSavedWallpaper(WallpaperHistory.WallpaperCommit saved)
    {
        var removed = saved.Replace.Select(PictureLibraryOrganization.Normalize).ToHashSet(StringComparer.Ordinal);
        var keptPath = PictureLibraryOrganization.Normalize(saved.Path);
        var next = new List<PictureItemViewModel>();
        PictureItemViewModel? existing = null;
        foreach (var picture in _allPictures)
        {
            var path = PictureLibraryOrganization.Normalize(picture.Path);
            if (removed.Contains(path))
            {
                picture.ReleaseThumbnail();
                continue;
            }

            if (path == keptPath)
            {
                existing = picture;
                picture.ReplaceRecord(saved.Record);
            }

            next.Add(picture);
        }

        if (existing is null)
            next.Add(new PictureItemViewModel(saved.Record));

        next.Sort(static (left, right) => PictureRecord.CompareNewest(left.Record, right.Record));
        _allPictures = next.ToArray();
        _countsStale = true;
        SavePictureCatalog();
        ApplyFilter();
    }

    private static DuplicateCandidate Candidate(PictureItemViewModel picture)
    {
        ulong? visual = null;
        if (!string.IsNullOrEmpty(picture.Record.VisualHash)
            && ulong.TryParse(picture.Record.VisualHash, System.Globalization.NumberStyles.HexNumber, System.Globalization.CultureInfo.InvariantCulture, out var bits))
            visual = bits;

        return new DuplicateCandidate(
            picture.Path,
            picture.Record.PixelWidth ?? 0,
            picture.Record.PixelHeight ?? 0,
            picture.Record.Length,
            picture.Record.ContentHash,
            visual,
            picture.Record.LastWriteTimeUtc);
    }

    private static bool SamePictures(IReadOnlyList<PictureItemViewModel> current, IReadOnlyList<PictureItemViewModel> next)
    {
        if (current.Count != next.Count)
            return false;

        for (var index = 0; index < current.Count; index++)
        {
            if (!ReferenceEquals(current[index], next[index]))
                return false;
        }

        return true;
    }

    private static bool SameFilterIds(IReadOnlyList<SizeFilterOption> next, IReadOnlyList<SizeFilterOption> current)
    {
        if (next.Count != current.Count)
            return false;

        for (var index = 0; index < next.Count; index++)
        {
            if (next[index].Id != current[index].Id)
                return false;
        }

        return true;
    }

    private static bool SameAspectIds(IReadOnlyList<AspectFilterOption> next, IReadOnlyList<AspectFilterOption> current)
    {
        if (next.Count != current.Count)
            return false;

        for (var index = 0; index < next.Count; index++)
        {
            if (next[index].Id != current[index].Id)
                return false;
        }

        return true;
    }

    private void PublishFilterCounts()
    {
        if (!_countsStale || !_hasPublished || SizeFilters.Count == 0)
            return;

        var visibility = new PictureVisibility(_settings.HiddenImages, _settings.HiddenFolders, _settings.ShownImages);
        var visible = new List<PictureItemViewModel>();
        foreach (var picture in _allPictures)
        {
            if (!visibility.IsHidden(picture.Path))
                visible.Add(picture);
        }

        var aspect = SelectedAspectFilter;
        var exactAspect = ExactAspectId();
        var exactSize = ExactResolution();
        var aspects = AspectFilters.Select(option => option with
        {
            Count = visible.Count(picture => option.Matches(picture.Record.PixelWidth, picture.Record.PixelHeight)),
            Exact = exactAspect is not null && option.Id == exactAspect,
        }).ToArray();
        var resolutions = SizeFilters.Select(option => MarkResolution(option with
        {
            Count = visible.Count(picture =>
                (aspect is null || aspect.Matches(picture.Record.PixelWidth, picture.Record.PixelHeight))
                && option.Matches(picture.Record.PixelWidth, picture.Record.PixelHeight)),
        }, exactSize)).ToArray();
        _countsStale = false;
        if (aspects.SequenceEqual(AspectFilters) && resolutions.SequenceEqual(SizeFilters))
            return;

        var aspectId = SelectedAspectFilter?.Id;
        var sizeId = SelectedSizeFilter?.Id;
        _refreshingCounts = true;
        _applyingFilterSelection = true;
        if (aspects.Length > 0)
        {
            AspectFilters = aspects;
            if (aspectId is not null)
                SelectedAspectFilter = aspects.FirstOrDefault(option => option.Id == aspectId) ?? SelectedAspectFilter;
        }

        SizeFilters = resolutions;
        if (sizeId is not null)
            SelectedSizeFilter = resolutions.FirstOrDefault(option => option.Id == sizeId);
        _applyingFilterSelection = false;
        _refreshingCounts = false;
    }

    private void OnMonitorChanged(MonitorViewModel monitor)
    {
        ApplyCommand.NotifyCanExecuteChanged();
        if (_showingCurrentWallpaper || monitor.AssignedPath is not null)
            return;

        CancelCompose();
        TakeOffTop(monitor.Device.Connector);
        if (_replay?.Token == _lastPaintToken && !_edits.Any(edit => edit.Token == _lastPaintToken))
            _lastPaintToken = 0;
        _wallpaperDirty = true;
        Status = $"Cleared {monitor.Device.Connector}.";
        _ = RefreshCompositePreviewAsync();
        ScheduleAutoApply();
    }

    partial void OnAutoApplyChanged(bool value)
    {
        if (_loadingSettings)
            return;

        _settings.AutoApply = value;
        _settings.Save();
        if (!value)
            _autoApply.Cancel();
        else
            _ = ApplyIfReadyAsync();
    }

    private void ScheduleAutoApply()
    {
        if (!AutoApply || _shuttingDown || _showingCurrentWallpaper)
            return;

        _autoApply.Schedule(ApplyIfReadyAsync);
    }

    private async Task ApplyIfReadyAsync()
    {
        while (IsApplying && !_shuttingDown)
        {
            var finished = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            void OnFinished(object? sender, EventArgs e)
            {
                ApplyFinished -= OnFinished;
                finished.TrySetResult();
            }

            ApplyFinished += OnFinished;
            if (!IsApplying)
            {
                ApplyFinished -= OnFinished;
                break;
            }

            await finished.Task;
        }

        if (!AutoApply || _shuttingDown || (!_wallpaperDirty && !HasAssignment()))
            return;

        await ApplyAsync();
    }

    private List<MonitorDevice> Devices() => Monitors.Select(monitor => monitor.Device).ToList();

    private void ApplySelection(IReadOnlyList<string> connectors)
    {
        var selected = connectors.ToHashSet(StringComparer.Ordinal);
        foreach (var monitor in Monitors)
            monitor.IsSelected = selected.Contains(monitor.Device.Connector);

        SyncFilterToSelection();
    }

    private void SyncFilterToSelection()
    {
        UpdateThumbnailEmphasis();
        var selected = Monitors.Where(monitor => monitor.IsSelected).Select(monitor => monitor.Device).ToList();
        if (SizeFilterCatalog.SelectionBounds(selected) is not { Width: > 0, Height: > 0 } bounds)
        {
            ApplyExactMarks();
            return;
        }

        var source = _allResolutions.Count > 0 ? _allResolutions : SizeFilters;
        var aspect = AspectFilters.FirstOrDefault(option => option.Id == SizeFilterCatalog.AspectOf(bounds.Width, bounds.Height).Id);
        _applyingFilterSelection = true;
        if (aspect is not null)
        {
            if (SelectedAspectFilter?.Id != aspect.Id)
                SelectedAspectFilter = aspect;

            var resolutions = SizeFilterCatalog.ForAspect(source, aspect);
            if (!SameFilterIds(resolutions, SizeFilters))
            {
                _countsStale = true;
                SizeFilters = resolutions;
            }
        }

        var match = SizeFilterCatalog.MatchSelection(SizeFilters, selected);
        var listed = match is null
            ? null
            : SizeFilters.FirstOrDefault(option => ReferenceEquals(option, match))
                ?? SizeFilters.FirstOrDefault(option => option.Id == match.Id);
        if (listed is not null && !ReferenceEquals(SelectedSizeFilter, listed))
        {
            if (_savedFilterId != listed.Id)
            {
                _savedFilterId = listed.Id;
                _settings.SizeFilterId = listed.Id;
                if (aspect is not null)
                {
                    _savedAspectId = aspect.Id;
                    _settings.AspectFilterId = aspect.Id;
                }

                _settings.Save();
            }

            SelectedSizeFilter = listed;
        }

        ApplyExactMarks();
        if (listed is not null)
        {
            var current = SizeFilters.FirstOrDefault(option => option.Id == listed.Id);
            if (current is not null && !ReferenceEquals(SelectedSizeFilter, current))
                SelectedSizeFilter = current;
        }

        _applyingFilterSelection = false;
        if (_countsStale)
            ApplyFilter();
    }

    private void UpdateThumbnailEmphasis()
    {
        var selection = ExactResolution();
        foreach (var picture in _allPictures)
            picture.SetResolutionExact(selection);
    }

    private void ApplyExactMarks()
    {
        if (AspectFilters.Count == 0 && SizeFilters.Count == 0)
            return;

        var aspectId = SelectedAspectFilter?.Id;
        var sizeId = SelectedSizeFilter?.Id;
        var exactAspect = ExactAspectId();
        var exactSize = ExactResolution();
        var aspects = AspectFilters.Select(option => option with { Exact = exactAspect is not null && option.Id == exactAspect }).ToArray();
        var resolutions = SizeFilters.Select(option => MarkResolution(option, exactSize)).ToArray();
        _refreshingCounts = true;
        AspectFilters = aspects;
        if (aspectId is not null)
            SelectedAspectFilter = aspects.FirstOrDefault(option => option.Id == aspectId) ?? SelectedAspectFilter;
        SizeFilters = resolutions;
        if (sizeId is not null)
            SelectedSizeFilter = resolutions.FirstOrDefault(option => option.Id == sizeId);
        _refreshingCounts = false;
    }

    private string? ExactAspectId()
    {
        if (ExactResolution() is not { } size)
            return null;

        var aspect = SizeFilterCatalog.AspectOf(size.Width, size.Height);
        return aspect.Id == SizeFilterCatalog.AnyId ? null : aspect.Id;
    }

    private (int Width, int Height)? ExactResolution()
    {
        var selected = Monitors.Where(monitor => monitor.IsSelected).Select(monitor => monitor.Device).ToList();
        return SizeFilterCatalog.SelectionBounds(selected);
    }

    private static SizeFilterOption MarkResolution(SizeFilterOption option, (int Width, int Height)? bounds) =>
        option with
        {
            Exact = bounds is { } size
                && option.Id is not (SizeFilterCatalog.AnyId or SizeFilterCatalog.MonitorsId)
                && option.Bands.Count == 1
                && option.Bands[0].Width == size.Width
                && option.Bands[0].Height == size.Height,
        };

    [RelayCommand(CanExecute = nameof(CanUpdate))]
    private async Task UpdateAsync()
    {
        IsUpdating = true;
        UpdateButtonLabel = "Updating…";
        try
        {
            Status = "Downloading update…";
            await _updates.ApplyAsync(CancellationToken.None);
            Status = "Restarting to finish the update…";
        }
        catch (Exception exception)
        {
            Status = exception.Message;
            UpdateButtonLabel = "Update available";
            IsUpdating = false;
        }
    }

    private bool CanUpdate() => UpdateAvailable && !IsUpdating;

    private List<ImagePlacement> BasePlus(IReadOnlyList<ImagePlacement> edits)
    {
        var placements = new List<ImagePlacement>(_base.Count + edits.Count);
        placements.AddRange(_base);
        placements.AddRange(edits);
        return placements;
    }

    private bool SameComposedBase() =>
        _composed is not null
        && _base.Count == 1
        && string.Equals(_base[0].Path, _composedPath, StringComparison.Ordinal);

    private void CancelCompose() => _applyCancellation?.Cancel();

    private void FoldIntoBase(SKBitmap bitmap, string path, IReadOnlyList<ImagePlacement> baked)
    {
        foreach (var edit in baked)
            _edits.Remove(edit);

        var connectors = Monitors.Select(monitor => monitor.Device.Connector).ToList();
        _base.Clear();
        _base.Add(new ImagePlacement(path, connectors));
        var previous = _composed;
        _composed = bitmap;
        _composedPath = path;
        if (!ReferenceEquals(previous, bitmap))
            previous?.Dispose();

        _showingCurrentWallpaper = true;
        try
        {
            foreach (var monitor in Monitors)
            {
                if (_edits.Any(edit => VisibleConnectors(edit).Contains(monitor.Device.Connector, StringComparer.Ordinal)))
                    continue;
                monitor.AssignedPath = null;
            }
        }
        finally
        {
            _showingCurrentWallpaper = false;
        }
    }

    private async Task ApplyImageAsync(string path, IReadOnlyList<MonitorViewModel> targets, bool announce = true)
    {
        CancelCompose();
        _composeFromReplay = false;
        var connectors = targets.Select(monitor => monitor.Device.Connector).ToList();
        var layer = new ImagePlacement(path, connectors, Token: ++_nextToken);
        _edits.Add(layer);
        _lastPaintToken = layer.Token;
        _wallpaperDirty = true;
        await RefreshCompositePreviewAsync();
        RememberAssignment(targets, path);
        if (announce)
        {
            var file = Path.GetFileName(path);
            Status = targets.Count == 1
                ? $"Assigned {file} to {targets[0].Device.DisplayName}."
                : $"Assigned {file} across {Describe(targets)}.";
            ScheduleAutoApply();
        }

        ApplyCommand.NotifyCanExecuteChanged();
    }

    private async Task ShowCurrentWallpapersAsync()
    {
        if (_shownCurrentWallpaper || _shuttingDown || Monitors.Count == 0)
            return;

        _shownCurrentWallpaper = true;
        CurrentWallpapers current;
        try
        {
            current = await _wallpapers.ReadAsync(CancellationToken.None);
        }
        catch (Exception exception)
        {
            Trace.WriteLine("Could not read the current wallpaper: " + exception.Message);
            return;
        }

        if (current.Desktop.Path is not string desktop || !File.Exists(desktop))
            return;

        var connectors = Monitors.Select(monitor => monitor.Device.Connector).ToList();
        _base.Clear();
        if (current.Desktop.ShowsAsOneSpan(connectors.Count))
            _base.Add(new ImagePlacement(desktop, connectors));
        else
        {
            foreach (var connector in connectors)
                _base.Add(new ImagePlacement(desktop, [connector]));
        }
    }

    private ImagePlacement? TakeOffTop(string connector)
    {
        for (var index = _edits.Count - 1; index >= 0; index--)
        {
            var visible = VisibleConnectors(_edits[index]);
            if (!visible.Contains(connector, StringComparer.Ordinal))
                continue;

            var remaining = visible.Where(item => !string.Equals(item, connector, StringComparison.Ordinal)).ToList();
            if (remaining.Count == 0)
                _edits.RemoveAt(index);
            else
                _edits[index] = _edits[index] with { Visible = remaining };

            return LayerCovering(_edits, connector) ?? LayerCovering(_base, connector);
        }

        return LayerCovering(_base, connector);
    }

    private static ImagePlacement? LayerCovering(List<ImagePlacement> layers, string connector)
    {
        for (var index = layers.Count - 1; index >= 0; index--)
        {
            if (VisibleConnectors(layers[index]).Contains(connector, StringComparer.Ordinal))
                return layers[index];
        }

        return null;
    }

    private static IReadOnlyList<string> VisibleConnectors(ImagePlacement placement) =>
        placement.Visible ?? placement.Connectors;

    public async Task ApplyScreenColorAsync(MonitorViewModel monitor, uint argb)
    {
        _backgroundColor = argb;
        CancelCompose();
        _composeFromReplay = false;
        var layer = new ImagePlacement(null, TargetConnectors(monitor), Color: argb | 0xFF000000, Token: ++_nextToken);
        _edits.Add(layer);
        _lastPaintToken = layer.Token;
        await RefreshCompositePreviewAsync();
        _wallpaperDirty = true;
        Status = $"Cleared {Describe(MonitorsFor(layer.Connectors))}.";
        ScheduleAutoApply();
        ApplyCommand.NotifyCanExecuteChanged();
    }

    public async Task ApplyFitAsync(MonitorViewModel monitor, ImageFit fit)
    {
        var connectors = TargetConnectors(monitor);
        var live = _edits.LastOrDefault(edit => edit.Token == _lastPaintToken && edit.Path is not null)
            ?? _edits.LastOrDefault(edit =>
                edit.Path is not null && VisibleConnectors(edit).Contains(monitor.Device.Connector, StringComparer.Ordinal));
        var fromReplay = false;
        ImagePlacement? source = live;
        if (source is null && _replay is { Path: not null } replay && _replayUnder is not null)
        {
            source = replay;
            fromReplay = true;
        }

        if (source?.Path is null)
        {
            Status = "Set an image on this screen first.";
            return;
        }

        CancelCompose();
        var outside = VisibleConnectors(source)
            .Where(connector => !connectors.Contains(connector, StringComparer.Ordinal))
            .ToList();
        if (fromReplay)
        {
            _edits.Clear();
            _composeFromReplay = true;
            if (outside.Count > 0)
                _edits.Add(source with { Visible = outside, Token = 0 });
        }
        else
        {
            _edits.Remove(source);
            if (outside.Count > 0)
                _edits.Add(source with { Visible = outside, Token = 0 });
        }

        var updated = source with
        {
            Connectors = connectors,
            Visible = null,
            Fit = fit,
            Token = ++_nextToken,
        };
        _edits.Add(updated);
        _lastPaintToken = updated.Token;
        if (fromReplay)
        {
            _replay = updated;
            _replayToken = updated.Token;
        }

        await RefreshCompositePreviewAsync();
        _wallpaperDirty = true;
        Status = $"{fit} on {Describe(MonitorsFor(connectors))}.";
        ScheduleAutoApply();
        ApplyCommand.NotifyCanExecuteChanged();
    }

    public uint BackgroundColor => _backgroundColor;

    private List<string> TargetConnectors(MonitorViewModel monitor)
    {
        var selected = Monitors.Where(item => item.IsSelected).Select(item => item.Device.Connector).ToList();
        if (selected.Count > 1 && selected.Contains(monitor.Device.Connector, StringComparer.Ordinal))
            return selected;

        return [monitor.Device.Connector];
    }

    private List<MonitorViewModel> MonitorsFor(IReadOnlyList<string> connectors) =>
        Monitors.Where(monitor => connectors.Contains(monitor.Device.Connector, StringComparer.Ordinal)).ToList();

    private async Task RefreshCompositePreviewAsync()
    {
        if (_shuttingDown || Monitors.Count == 0)
            return;

        var devices = Devices();
        var fromReplay = _composeFromReplay && _replayUnder is not null;
        var placements = fromReplay ? _edits.ToArray() : BasePlus(_edits).ToArray();
        var under = fromReplay ? _replayUnder : null;
        if (placements.Length == 0 && under is null)
            return;

        IReadOnlyDictionary<string, byte[]> pngs;
        try
        {
            pngs = await Task.Run(() => WallpaperComposer.PreviewPngs(devices, placements, under, 1024, CancellationToken.None));
        }
        catch (Exception exception)
        {
            Status = exception.Message;
            return;
        }

        _showingCurrentWallpaper = true;
        try
        {
            foreach (var monitor in Monitors)
            {
                if (pngs.TryGetValue(monitor.Device.Connector, out var png))
                {
                    var bitmap = OpenPng(png);
                    if (bitmap is not null)
                        monitor.SetPreview(bitmap);
                }

                var top = LayerCovering(_edits, monitor.Device.Connector);
                var path = top?.Path ?? (top?.Color is uint color ? $"#{color:X8}" : null);
                if (monitor.AssignedPath != path)
                    monitor.AssignedPath = path;
            }
        }
        finally
        {
            _showingCurrentWallpaper = false;
        }
    }

    private async Task RefreshSpanPreviewsAsync() => await RefreshCompositePreviewAsync();

    private void RememberAssignment(IReadOnlyList<MonitorViewModel> targets, string path)
    {
        _showingCurrentWallpaper = true;
        try
        {
            foreach (var monitor in targets)
            {
                if (monitor.AssignedPath != path)
                    monitor.AssignedPath = path;
            }
        }
        finally
        {
            _showingCurrentWallpaper = false;
        }
    }

    private static string Describe(IReadOnlyList<MonitorViewModel> targets)
    {
        var names = targets
            .OrderBy(monitor => monitor.Device.Y)
            .ThenBy(monitor => monitor.Device.X)
            .Select(monitor => monitor.Device.DisplayName)
            .ToList();
        if (names.Count < 2)
            return names.FirstOrDefault() ?? "";
        if (names.Count == 2)
            return $"{names[0]} and {names[1]}";

        return string.Join(", ", names.Take(names.Count - 1)) + ", and " + names[^1];
    }

    private static Bitmap? OpenPng(byte[]? png)
    {
        if (png is null)
            return null;

        try
        {
            return new Bitmap(new MemoryStream(png));
        }
        catch (Exception)
        {
            return null;
        }
    }
}

public sealed record IgnoredFolder(string Path, string Label, int HiddenImages);
