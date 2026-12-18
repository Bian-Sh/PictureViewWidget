using System.Windows;

namespace PictureViewWidget;

internal partial class ExitAppDialog : Window
{
    internal ExitAppDialog(WidgetWindow owner)
    {
        InitializeComponent();
        Owner = owner;
    }

    private void OnCancel(object sender, RoutedEventArgs e) => DialogResult = false;

    private void OnExit(object sender, RoutedEventArgs e) => DialogResult = true;
}
