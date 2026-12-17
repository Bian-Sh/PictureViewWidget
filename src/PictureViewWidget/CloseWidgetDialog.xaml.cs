using System.Windows;

namespace PictureViewWidget;

internal partial class CloseWidgetDialog : Window
{
    internal enum Choice { Cancel, CloseCurrent, ExitAll }

    internal CloseWidgetDialog(WidgetWindow owner)
    {
        InitializeComponent();
        Owner = owner;
    }

    internal Choice Selection { get; private set; }

    private void OnCancel(object sender, RoutedEventArgs e) => DialogResult = false;

    private void OnCloseCurrent(object sender, RoutedEventArgs e) => Select(Choice.CloseCurrent);

    private void OnExitAll(object sender, RoutedEventArgs e) => Select(Choice.ExitAll);

    private void Select(Choice choice)
    {
        Selection = choice;
        DialogResult = true;
    }
}
