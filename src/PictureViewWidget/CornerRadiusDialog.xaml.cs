using System.Windows;

namespace PictureViewWidget;

internal partial class CornerRadiusDialog : Window
{
    internal CornerRadiusDialog(WidgetWindow owner, int radius, Action<int> preview)
    {
        InitializeComponent();
        Owner = owner;
        Radius.Maximum = AlbumState.MaxCornerRadius;
        Radius.Value = radius;
        Radius.ValueChanged += (_, _) => preview(Value);
    }

    internal int Value => (int)Radius.Value;

    private void OnCancel(object sender, RoutedEventArgs e) => DialogResult = false;

    private void OnSave(object sender, RoutedEventArgs e) => DialogResult = true;
}
