using System.Windows;

namespace PictureViewWidget;

internal readonly record struct ViewState(double Zoom, double CenterX, double CenterY)
{
    public static ViewState Fit => new(1, .5, .5);

    public ViewState Turn(int quarterTurns) => (quarterTurns & 3) switch
    {
        1 => new(Zoom, 1 - CenterY, CenterX),
        2 => new(Zoom, 1 - CenterX, 1 - CenterY),
        3 => new(Zoom, CenterY, 1 - CenterX),
        _ => this
    };
}

internal sealed class Viewport
{
    private bool _fill;
    private ViewState _requestedState = ViewState.Fit;

    public Size ImageSize { get; private set; } = new(1, 1);
    public Size CanvasSize { get; private set; } = new(1, 1);
    public ViewState State { get; private set; } = ViewState.Fit;
    public double BaseScale => _fill
        ? Math.Max(CanvasSize.Width / ImageSize.Width, CanvasSize.Height / ImageSize.Height)
        : Math.Min(CanvasSize.Width / ImageSize.Width, CanvasSize.Height / ImageSize.Height);
    public double Scale => BaseScale * State.Zoom;
    public bool CanPan => ImageSize.Width * Scale > CanvasSize.Width + 0.000001 ||
        ImageSize.Height * Scale > CanvasSize.Height + 0.000001;
    public Rect ImageBounds => new(Origin(State.CenterX, ImageSize.Width, CanvasSize.Width),
        Origin(State.CenterY, ImageSize.Height, CanvasSize.Height), ImageSize.Width * Scale, ImageSize.Height * Scale);
    public Rect VisibleSource => ToSource(new Rect(CanvasSize));

    public void Open(Size image, ViewState state, Size? canvas = null, bool fill = false)
    {
        ImageSize = image;
        _fill = fill;
        if (canvas is { Width: > 0, Height: > 0 } size)
            CanvasSize = size;
        Apply(state);
    }

    public void Resize(Size canvas)
    {
        if (canvas.Width <= 0 || canvas.Height <= 0)
            return;

        CanvasSize = canvas;
        Apply(_requestedState);
    }

    public void Reset() => Apply(ViewState.Fit);

    public bool ZoomAt(Point point, int delta)
    {
        var zoom = LimitZoom(State.Zoom * Math.Pow(1.16, delta / 120d));
        if (Math.Abs(zoom - State.Zoom) < 0.000001)
            return false;

        var source = ToSource(point);
        var scale = BaseScale * zoom;
        Apply(new ViewState(zoom,
            (source.X + (CanvasSize.Width / 2 - point.X) / scale) / ImageSize.Width,
            (source.Y + (CanvasSize.Height / 2 - point.Y) / scale) / ImageSize.Height));
        return true;
    }

    public void Pan(Vector distance)
    {
        if (CanPan)
            Apply(State with
            {
                CenterX = State.CenterX - distance.X / (Scale * ImageSize.Width),
                CenterY = State.CenterY - distance.Y / (Scale * ImageSize.Height)
            });
    }

    public Rect PreviewAt(Point sourcePoint)
    {
        var size = VisibleSource.Size;
        return new Rect(
            Math.Clamp(sourcePoint.X - size.Width / 2, 0, Math.Max(0, ImageSize.Width - size.Width)),
            Math.Clamp(sourcePoint.Y - size.Height / 2, 0, Math.Max(0, ImageSize.Height - size.Height)),
            size.Width, size.Height);
    }

    public bool CenterOn(Point sourcePoint)
    {
        var preview = PreviewAt(sourcePoint);
        var before = State;
        Apply(before with
        {
            CenterX = (preview.X + preview.Width / 2) / ImageSize.Width,
            CenterY = (preview.Y + preview.Height / 2) / ImageSize.Height
        });
        return State != before;
    }

    public bool ZoomTo(Rect region)
    {
        var source = ToSource(region);
        if (source.IsEmpty || source.Width * Scale < 8 || source.Height * Scale < 8)
            return false;

        var scale = Math.Min(CanvasSize.Width / source.Width, CanvasSize.Height / source.Height);
        if (scale <= Scale * 1.000001)
            return false;

        Apply(new ViewState(scale / BaseScale, (source.X + source.Width / 2) / ImageSize.Width,
            (source.Y + source.Height / 2) / ImageSize.Height));
        return true;
    }

    public Point ToSource(Point point)
    {
        var bounds = ImageBounds;
        return new Point((point.X - bounds.X) / Scale, (point.Y - bounds.Y) / Scale);
    }

    public Rect ToSource(Rect region)
    {
        if (region.IsEmpty)
            return Rect.Empty;

        region.Intersect(new Rect(CanvasSize));
        var bounds = ImageBounds;
        region.Intersect(bounds);
        return region.IsEmpty ? Rect.Empty : new Rect((region.X - bounds.X) / Scale,
            (region.Y - bounds.Y) / Scale, region.Width / Scale, region.Height / Scale);
    }

    public bool ShowMinimap(double dpiScale)
    {
        var visible = VisibleSource;
        return Math.Abs(Scale * dpiScale - 1) > 0.005 &&
            (visible.Width < ImageSize.Width - 0.001 || visible.Height < ImageSize.Height - 0.001);
    }

    private void Apply(ViewState state)
    {
        _requestedState = state;
        var zoom = LimitZoom(state.Zoom);
        var scale = BaseScale * zoom;
        State = new ViewState(zoom, LimitCenter(state.CenterX, CanvasSize.Width, ImageSize.Width * scale),
            LimitCenter(state.CenterY, CanvasSize.Height, ImageSize.Height * scale));
    }

    private double LimitZoom(double value) => Math.Clamp(double.IsFinite(value) ? value : 1, 1,
        Math.Max(16, 2 / BaseScale));

    private static double LimitCenter(double value, double canvas, double image)
    {
        var inset = Math.Min(.5, canvas / (2 * image));
        return Math.Clamp(double.IsFinite(value) ? value : .5, inset, 1 - inset);
    }

    private double Origin(double center, double image, double canvas) => canvas / 2 - center * image * Scale;
}
