using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace PictureViewWidget;

internal sealed class ScrubbableSizeBox : TextBox
{
    private int? _lastValidValue;
    private double? _pointerX;
    private double _dragValue;
    private bool _dragging;

    public ScrubbableSizeBox()
    {
        AllowDrop = false;
        Cursor = Cursors.SizeWE;
        ForceCursor = true;
        InputMethod.SetIsInputMethodEnabled(this, false);
        DataObject.AddPastingHandler(this, (_, e) =>
        {
            if (e.DataObject.GetData(DataFormats.UnicodeText) is not string text || !IsDigits(text))
                e.CancelCommand();
        });
    }

    internal int Minimum { get; private set; } = 1;
    internal int Maximum { get; private set; } = int.MaxValue;

    internal void SetRange(int minimum, int maximum, double initial)
    {
        Minimum = minimum;
        Maximum = maximum;
        Text = Format((int)Math.Clamp(Math.Round(initial), Minimum, Maximum));
    }

    internal bool TryRead(out int value) => int.TryParse(Text, NumberStyles.None, CultureInfo.InvariantCulture, out value) &&
        value >= Minimum && value <= Maximum;

    protected override void OnTextChanged(TextChangedEventArgs e)
    {
        if (TryRead(out var value))
            _lastValidValue = value;
        base.OnTextChanged(e);
    }

    protected override void OnPreviewTextInput(TextCompositionEventArgs e)
    {
        if (!IsDigits(e.Text))
            e.Handled = true;
        else
            base.OnPreviewTextInput(e);
    }

    protected override void OnPreviewMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        if (e.ClickCount == 1 && !IsReadOnly)
        {
            Focus();
            if (CaptureMouse())
            {
                BeginScrub(e.GetPosition(this).X);
                e.Handled = true;
                return;
            }
        }
        base.OnPreviewMouseLeftButtonDown(e);
    }

    protected override void OnPreviewMouseMove(MouseEventArgs e)
    {
        if (_pointerX is null)
        {
            base.OnPreviewMouseMove(e);
            return;
        }
        if (e.LeftButton == MouseButtonState.Pressed)
            ScrubTo(e.GetPosition(this).X);
        else
            EndScrub();
        e.Handled = true;
    }

    protected override void OnPreviewMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        if (_pointerX is null)
        {
            base.OnPreviewMouseLeftButtonUp(e);
            return;
        }
        ScrubTo(e.GetPosition(this).X);
        if (!EndScrub())
            SelectAll();
        e.Handled = true;
    }

    protected override void OnLostMouseCapture(MouseEventArgs e)
    {
        _pointerX = null;
        _dragging = false;
        base.OnLostMouseCapture(e);
    }

    internal void BeginScrub(double x)
    {
        _pointerX = x;
        _dragValue = Math.Clamp(_lastValidValue ?? Minimum, Minimum, Maximum);
        _dragging = false;
    }

    internal void ScrubTo(double x)
    {
        if (_pointerX is not { } previous)
            return;
        var delta = x - previous;
        if (!_dragging && Math.Abs(delta) < Math.Max(1, SystemParameters.MinimumHorizontalDragDistance))
            return;

        _dragging = true;
        _pointerX = x;
        _dragValue = Math.Clamp(_dragValue + delta, Minimum, Maximum);
        var text = Format((int)Math.Round(_dragValue, MidpointRounding.AwayFromZero));
        if (text != Text)
            SetCurrentValue(TextProperty, text);
    }

    internal bool EndScrub()
    {
        var wasDragging = _dragging;
        _pointerX = null;
        _dragging = false;
        if (IsMouseCaptured)
            ReleaseMouseCapture();
        return wasDragging;
    }

    private static bool IsDigits(string text) => text.Length > 0 && text.All(char.IsAsciiDigit);

    private static string Format(int value) => value.ToString(CultureInfo.InvariantCulture);
}
