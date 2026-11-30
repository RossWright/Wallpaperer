using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Wallpaperer.ViewModels;

namespace Wallpaperer.Views;

public partial class IgnoredFoldersDialog : Window
{
    private readonly MainWindowViewModel? _viewModel;

    public IgnoredFoldersDialog()
    {
        InitializeComponent();
    }

    public IgnoredFoldersDialog(MainWindowViewModel viewModel)
        : this()
    {
        _viewModel = viewModel;
        Rebuild();
    }

    private void Rebuild()
    {
        if (_viewModel is not MainWindowViewModel viewModel)
            return;

        Folders.Children.Clear();
        var folders = viewModel.IgnoredFolders();
        if (folders.Count == 0)
        {
            Folders.Children.Add(new TextBlock
            {
                Text = "No folders are ignored.",
                Foreground = new SolidColorBrush(Color.Parse("#8A93A3")),
                Margin = new Avalonia.Thickness(4),
            });
            return;
        }

        foreach (var folder in folders)
        {
            var row = new Grid
            {
                ColumnDefinitions = new ColumnDefinitions("*,80,36"),
                ColumnSpacing = 12,
            };
            var label = new TextBlock
            {
                Text = folder.Label,
                VerticalAlignment = VerticalAlignment.Center,
                TextWrapping = TextWrapping.Wrap,
            };
            ToolTip.SetTip(label, folder.Path);
            var images = new TextBlock
            {
                Text = folder.HiddenImages.ToString(),
                VerticalAlignment = VerticalAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Right,
            };
            var remove = CircleIconButton("Remove", "M19,6.41 L17.59,5 L12,10.59 L6.41,5 L5,6.41 L10.59,12 L5,17.59 L6.41,19 L12,13.41 L17.59,19 L19,17.59 L13.41,12 Z");
            remove.Tag = folder.Path;
            remove.Click += (_, _) =>
            {
                if (remove.Tag is string path)
                    viewModel.ShowFolder(path);
                Rebuild();
            };
            Grid.SetColumn(images, 1);
            Grid.SetColumn(remove, 2);
            row.Children.Add(label);
            row.Children.Add(images);
            row.Children.Add(remove);
            Folders.Children.Add(row);
        }
    }

    private static Button CircleIconButton(string tip, string data)
    {
        var button = new Button
        {
            Width = 36,
            Height = 36,
            Padding = new Avalonia.Thickness(0),
            HorizontalContentAlignment = HorizontalAlignment.Center,
            VerticalContentAlignment = VerticalAlignment.Center,
            Background = Brushes.Transparent,
            BorderBrush = new SolidColorBrush(Color.Parse("#8A93A3")),
            BorderThickness = new Avalonia.Thickness(1),
            CornerRadius = new Avalonia.CornerRadius(18),
        };
        ToolTip.SetTip(button, tip);
        var icon = new Avalonia.Controls.Shapes.Path
        {
            Stretch = Stretch.Uniform,
            Data = Geometry.Parse(data),
        };
        icon.Bind(Avalonia.Controls.Shapes.Shape.FillProperty, new Binding(nameof(Button.Foreground)) { Source = button });
        button.Content = new Viewbox
        {
            Width = 16,
            Height = 16,
            Child = icon,
        };
        return button;
    }

    private async void AddFolder(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        var chosen = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = "Ignore folder",
            AllowMultiple = false,
        });
        var path = chosen.Count == 0 ? null : chosen[0].TryGetLocalPath();
        if (string.IsNullOrWhiteSpace(path) || _viewModel is null)
            return;

        _viewModel.HideFolder(path);
        Rebuild();
    }
}
