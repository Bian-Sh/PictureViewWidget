using System.Runtime.InteropServices;
using System.Windows;

namespace PictureViewWidget;

internal static class WindowPlacement
{
    public const double DockHeight = 26;
    public const double GripInset = DockHeight / 2;

    public static Rect Fit(Size photo, double widthDip, ScreenAnchor anchor, Rect workArea, double dpi)
    {
        var size = Measure(photo, widthDip, workArea.Size, dpi);
        return new Rect(Math.Clamp(Math.Round(anchor.X - size.Width / 2), workArea.Left, workArea.Right - size.Width),
            Math.Clamp(Math.Round(anchor.Y + GripInset * dpi - size.Height), workArea.Top, workArea.Bottom - size.Height),
            size.Width, size.Height);
    }

    public static Rect ResizeFromCorner(Size photo, double widthDip, Point origin, Rect workArea, double dpi)
    {
        var minWidth = Math.Min(workArea.Width, Math.Round(240 * dpi));
        var minHeight = Math.Min(workArea.Height, Math.Round((152 + DockHeight) * dpi));
        var left = Math.Clamp(origin.X, workArea.Left, workArea.Right - minWidth);
        var top = Math.Clamp(origin.Y, workArea.Top, workArea.Bottom - minHeight);
        return new Rect(new Point(left, top), Measure(photo, widthDip, new Size(workArea.Right - left, workArea.Bottom - top), dpi));
    }

    private static Size Measure(Size photo, double widthDip, Size available, double dpi)
    {
        var width = Math.Min(available.Width, Math.Round(Math.Max(240, widthDip) * dpi));
        var height = Math.Min(available.Height, Math.Round(Math.Max(152 * dpi, width * photo.Height / photo.Width) + DockHeight * dpi));
        return new Size(width, height);
    }

    public static ScreenAnchor Anchor(Rect rect, double dpi) => new(rect.Left + rect.Width / 2, rect.Bottom - GripInset * dpi);

    public static Size CanvasSize(Rect rect, double dpi) =>
        new(rect.Width / dpi, Math.Max(1, rect.Height / dpi - DockHeight));

    public static Size FittedCanvasSize(Size photo, double widthDip, Rect workArea, double dpi) =>
        CanvasSize(new Rect(Measure(photo, widthDip, workArea.Size, dpi)), dpi);

    public static (Rect Area, double Dpi) WorkArea(ScreenAnchor? anchor)
    {
        var point = anchor is { } saved ? new NativePoint((int)saved.X, (int)saved.Y) : new NativePoint(0, 0);
        var monitor = MonitorFromPoint(point, 2);
        var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        var area = GetMonitorInfo(monitor, ref info) ? info.Work.AsRect() : SystemParameters.WorkArea;
        var scale = GetDpiForMonitor(monitor, 0, out var dpi, out _) == 0 && dpi > 0 ? dpi / 96d : 1;
        return (area, scale);
    }

    public static Rect Bounds(nint window) => GetWindowRect(window, out var bounds) ? bounds.AsRect() : Rect.Empty;

    public static void Apply(nint window, Rect rect) =>
        SetWindowPos(window, 0, (int)rect.X, (int)rect.Y, (int)rect.Width, (int)rect.Height, 0x0014);

    public static void Move(nint window, Point origin) =>
        SetWindowPos(window, 0, (int)Math.Round(origin.X), (int)Math.Round(origin.Y), 0, 0, 0x0015);

    public static void ClearFrame(nint window)
    {
        uint square = 1;
        uint noBorder = 0xfffffffe;
        DwmSetWindowAttribute(window, 33, ref square, sizeof(uint));
        DwmSetWindowAttribute(window, 34, ref noBorder, sizeof(uint));
    }

    [StructLayout(LayoutKind.Sequential)]
    private readonly record struct NativePoint(int X, int Y);

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect
    {
        public int Left, Top, Right, Bottom;
        public readonly Rect AsRect() => new(Left, Top, Right - Left, Bottom - Top);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MonitorInfo
    {
        public int Size;
        public NativeRect Monitor, Work;
        public int Flags;
    }

    [DllImport("user32.dll")]
    private static extern nint MonitorFromPoint(NativePoint point, uint flags);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool GetMonitorInfo(nint monitor, ref MonitorInfo info);

    [DllImport("shcore.dll")]
    private static extern int GetDpiForMonitor(nint monitor, int type, out uint x, out uint y);

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(nint window, out NativeRect rect);

    [DllImport("user32.dll")]
    private static extern bool SetWindowPos(nint window, nint after, int x, int y, int width, int height, uint flags);

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(nint window, int attribute, ref uint value, int size);
}
