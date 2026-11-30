using Avalonia.Controls;
using Avalonia.Interactivity;

namespace Wallpaperer.Views;

public partial class UpdateDialog : Window
{
    public UpdateDialog()
    {
        InitializeComponent();
    }

    private void UpdateNow(object? sender, RoutedEventArgs e) => Close(true);

    private void Skip(object? sender, RoutedEventArgs e) => Close(false);
}
