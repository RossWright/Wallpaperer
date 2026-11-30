using System.Collections.Specialized;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.VisualTree;
using Wallpaperer.Services;
using Wallpaperer.ViewModels;

namespace Wallpaperer.Controls;

public partial class MonitorArrangement : UserControl
{
    private MainWindowViewModel? _viewModel;
    private string? _pressConnector;
    private Point _pressPoint;
    private bool _tracking;
    private bool _fromEmpty;
    private bool _draggingSelection;
    private bool _extendSelection;

    public MonitorArrangement()
    {
        InitializeComponent();
        DragRect.ZIndex = 2;
        Loaded += (_, _) => Sync();
        PointerPressed += OnPointerPressed;
        PointerMoved += OnPointerMoved;
        PointerReleased += OnPointerReleased;
        PointerCaptureLost += (_, _) => EndSelectionGesture();
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (_viewModel is not null)
            _viewModel.Monitors.CollectionChanged -= OnMonitorsChanged;

        _viewModel = DataContext as MainWindowViewModel;
        if (_viewModel is not null)
            _viewModel.Monitors.CollectionChanged += OnMonitorsChanged;

        Sync();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        if (_viewModel is not null)
            _viewModel.Monitors.CollectionChanged -= OnMonitorsChanged;

        base.OnDetachedFromVisualTree(e);
    }

    protected override void OnSizeChanged(SizeChangedEventArgs e)
    {
        base.OnSizeChanged(e);
        Sync();
    }

    private void OnMonitorsChanged(object? sender, NotifyCollectionChangedEventArgs e) => Sync();

    private void Sync()
    {
        if (_viewModel is null)
            return;

        _viewModel.ArrangeMonitors(Bounds.Width, Bounds.Height);
        var wanted = _viewModel.Monitors.ToDictionary(monitor => monitor.Device.Connector);
        foreach (var tile in Surface.Children.OfType<MonitorTile>().ToList())
        {
            if (tile.DataContext is not MonitorViewModel monitor || !wanted.ContainsKey(monitor.Device.Connector))
                Surface.Children.Remove(tile);
        }

        var existing = Surface.Children.OfType<MonitorTile>()
            .Where(tile => tile.DataContext is MonitorViewModel)
            .ToDictionary(tile => ((MonitorViewModel)tile.DataContext!).Device.Connector);

        foreach (var monitor in _viewModel.Monitors)
        {
            if (!existing.TryGetValue(monitor.Device.Connector, out var tile))
            {
                tile = new MonitorTile { DataContext = monitor };
                Surface.Children.Add(tile);
            }

            Canvas.SetLeft(tile, monitor.ViewX);
            Canvas.SetTop(tile, monitor.ViewY);
            tile.Width = monitor.ViewWidth;
            tile.Height = monitor.ViewHeight;
        }
    }

    private void OnPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (_viewModel is null || !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
            return;
        if (e.Source is Button || (e.Source is Visual visual && visual.FindAncestorOfType<Button>() is not null))
            return;

        var point = e.GetPosition(Surface);
        var monitor = HitMonitor(point);
        _tracking = true;
        _fromEmpty = monitor is null;
        _pressConnector = monitor?.Device.Connector;
        _pressPoint = point;
        _draggingSelection = false;
        _extendSelection = e.KeyModifiers.HasFlag(KeyModifiers.Shift) || e.KeyModifiers.HasFlag(KeyModifiers.Control);
        e.Pointer.Capture(this);
        e.Handled = true;
    }

    private void OnPointerMoved(object? sender, PointerEventArgs e)
    {
        if (_viewModel is null || !_tracking || !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
            return;

        var point = e.GetPosition(Surface);
        if (!_draggingSelection
            && Math.Abs(point.X - _pressPoint.X) < 6
            && Math.Abs(point.Y - _pressPoint.Y) < 6)
            return;

        _draggingSelection = true;
        ShowDragRect(_pressPoint, point);
        if (_fromEmpty)
            SelectMarquee(_pressPoint, point);
        else if (_pressConnector is not null)
        {
            var under = HitMonitor(point);
            if (under is not null)
                _viewModel.SelectRange(_pressConnector, under.Device.Connector);
        }
    }

    private void OnPointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (_viewModel is null || !_tracking)
            return;

        if (!_draggingSelection)
        {
            if (_fromEmpty)
                _viewModel.ClearSelection();
            else if (_pressConnector is not null && _extendSelection)
                _viewModel.ExtendSelection(_pressConnector);
            else if (_pressConnector is not null)
                _viewModel.SelectOnly(_pressConnector);
        }
        else if (_fromEmpty)
            SelectMarquee(_pressPoint, e.GetPosition(Surface));

        EndSelectionGesture();
        e.Pointer.Capture(null);
        e.Handled = true;
    }

    private void SelectMarquee(Point start, Point end)
    {
        if (_viewModel is null)
            return;

        var left = Math.Min(start.X, end.X);
        var top = Math.Min(start.Y, end.Y);
        var right = Math.Max(start.X, end.X);
        var bottom = Math.Max(start.Y, end.Y);
        var hits = MonitorSelection.Intersecting(
            _viewModel.Monitors.Select(monitor => new MonitorSelection.ViewRect(
                monitor.Device.Connector,
                monitor.ViewX,
                monitor.ViewY,
                monitor.ViewWidth,
                monitor.ViewHeight)).ToArray(),
            left,
            top,
            right,
            bottom);
        _viewModel.SelectConnectors(hits);
    }

    private void ShowDragRect(Point start, Point end)
    {
        var x = Math.Min(start.X, end.X);
        var y = Math.Min(start.Y, end.Y);
        Canvas.SetLeft(DragRect, x);
        Canvas.SetTop(DragRect, y);
        DragRect.Width = Math.Max(1, Math.Abs(end.X - start.X));
        DragRect.Height = Math.Max(1, Math.Abs(end.Y - start.Y));
        DragRect.IsVisible = true;
    }

    private void EndSelectionGesture()
    {
        _tracking = false;
        _fromEmpty = false;
        _pressConnector = null;
        _draggingSelection = false;
        DragRect.IsVisible = false;
    }

    private MonitorViewModel? HitMonitor(Point point) =>
        _viewModel?.Monitors.FirstOrDefault(monitor =>
            point.X >= monitor.ViewX
            && point.Y >= monitor.ViewY
            && point.X < monitor.ViewX + monitor.ViewWidth
            && point.Y < monitor.ViewY + monitor.ViewHeight);
}
