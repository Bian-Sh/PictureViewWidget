using System.Windows;
using System.Windows.Interop;

namespace PictureViewWidget;

internal partial class CustomSizeDialog : Window
{
    private readonly App _app;
    private readonly Action<AlbumDimensions> _preview;

    internal CustomSizeDialog(WidgetWindow owner, App app, AlbumDimensions initial, Rect area, double dpi,
        Action<AlbumDimensions> preview)
    {
        _app = app;
        _preview = preview;
        InitializeComponent();
        Owner = owner;
        ConfigureInput(WidthInput, initial.Width, area.Width / dpi, AlbumDimensions.MinWidth);
        ConfigureInput(HeightInput, initial.Height, area.Height / dpi - WindowPlacement.DockHeight, AlbumDimensions.MinHeight);
        WidthInput.TextChanged += (_, _) => UpdatePreview();
        HeightInput.TextChanged += (_, _) => UpdatePreview();
        Loaded += (_, _) =>
        {
            UpdatePreview();
            var ownerBounds = WindowPlacement.Bounds(new WindowInteropHelper(owner).Handle);
            var hwnd = new WindowInteropHelper(this).Handle;
            var dialogBounds = WindowPlacement.Bounds(hwnd);
            if (!ownerBounds.IsEmpty && !dialogBounds.IsEmpty)
                WindowPlacement.Move(hwnd, WindowPlacement.PlaceEditor(ownerBounds, dialogBounds.Size, area, 12 * dpi));
            WidthInput.Focus();
            WidthInput.SelectAll();
        };
    }

    internal AlbumDimensions Value { get; private set; }

    private void UpdatePreview()
    {
        var widthValid = WidthInput.TryRead(out var width);
        var heightValid = HeightInput.TryRead(out var height);
        SaveButton.IsEnabled = widthValid && heightValid;
        RangeError.Text = !widthValid ? _app.Text("CustomSizeWidthRange", WidthInput.Minimum, WidthInput.Maximum) :
            !heightValid ? _app.Text("CustomSizeHeightRange", HeightInput.Minimum, HeightInput.Maximum) : "";

        var next = new AlbumDimensions(width, height);
        if (!SaveButton.IsEnabled || Value == next)
            return;
        Value = next;
        _preview(next);
    }

    private static void ConfigureInput(ScrubbableSizeBox input, double initial, double available, double minimum)
    {
        var maximum = (int)Math.Clamp(Math.Floor(available), 1, AlbumDimensions.MaxDimension);
        input.SetRange(Math.Min((int)minimum, maximum), maximum, initial);
    }

    private void OnCancel(object sender, RoutedEventArgs e) => DialogResult = false;

    private void OnSave(object sender, RoutedEventArgs e)
    {
        if (SaveButton.IsEnabled)
            DialogResult = true;
    }
}
