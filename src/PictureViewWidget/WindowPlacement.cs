using System.Runtime.InteropServices;
using System.Text;
using System.Windows;

namespace PictureViewWidget;

internal readonly record struct ForegroundCoverage(nint Window, Rect ClientBounds);

internal static class WindowPlacement
{
    public const double DockHeight = 26;
    public const double GripInset = DockHeight / 2;
    private const int WindowStyle = -16;
    private const int ExtendedWindowStyle = -20;
    private const int Caption = 0x00C00000;
    private const int TopmostStyle = 0x00000008;
    private const uint ZOrderOnly = 0x0213;

    public static Rect Fit(Size photo, AlbumLayout layout, ScreenAnchor anchor, Rect workArea, double dpi)
    {
        var size = Measure(photo, layout, workArea.Size, dpi);
        return new Rect(Math.Clamp(Math.Round(anchor.X - size.Width / 2), workArea.Left, workArea.Right - size.Width),
            Math.Clamp(Math.Round(anchor.Y + GripInset * dpi - size.Height), workArea.Top, workArea.Bottom - size.Height),
            size.Width, size.Height);
    }

    public static Rect ResizeFromCorner(Size photo, AlbumLayout layout, Point origin, Rect workArea, double dpi)
    {
        var minimum = Measure(new Size(1, 1), layout with
        {
            Mode = layout.Mode == AlbumSizeMode.Picture ? AlbumSizeMode.Custom : layout.Mode,
            Dimensions = new(AlbumDimensions.MinWidth, AlbumDimensions.MinHeight)
        }, workArea.Size, dpi);
        var left = Math.Clamp(origin.X, workArea.Left, workArea.Right - minimum.Width);
        var top = Math.Clamp(origin.Y, workArea.Top, workArea.Bottom - minimum.Height);
        return new Rect(new Point(left, top), Measure(photo, layout, new Size(workArea.Right - left, workArea.Bottom - top), dpi));
    }

    private static Size Measure(Size photo, AlbumLayout layout, Size available, double dpi)
    {
        var dimensions = layout.Dimensions.Normalize();
        var dock = DockHeight * dpi;
        if (layout.LockedRatio is { } ratio)
        {
            var maxWidth = Math.Min(available.Width, Math.Max(1, available.Height - dock) * ratio);
            var wantedWidth = Math.Max(dimensions.Width, AlbumDimensions.MinHeight * ratio) * dpi;
            var fittedWidth = Math.Min(maxWidth, wantedWidth);
            return new Size(Math.Min(available.Width, Math.Max(1, Math.Round(fittedWidth))),
                Math.Min(available.Height, Math.Round(fittedWidth / ratio + dock)));
        }

        var width = Math.Min(available.Width, Math.Round(dimensions.Width * dpi));
        var canvasHeight = layout.Mode == AlbumSizeMode.Custom ? dimensions.Height * dpi : width * photo.Height / photo.Width;
        var height = Math.Min(available.Height, Math.Round(Math.Max(AlbumDimensions.MinHeight * dpi, canvasHeight) + dock));
        return new Size(width, height);
    }

    public static ScreenAnchor Anchor(Rect rect, double dpi) => new(rect.Left + rect.Width / 2, rect.Bottom - GripInset * dpi);

    public static Size CanvasSize(Rect rect, double dpi) =>
        new(rect.Width / dpi, Math.Max(1, rect.Height / dpi - DockHeight));

    public static Size FittedCanvasSize(Size photo, AlbumLayout layout, Rect workArea, double dpi) =>
        CanvasSize(new Rect(Measure(photo, layout, workArea.Size, dpi)), dpi);

    public static Point PlaceEditor(Rect owner, Size editor, Rect workArea, double gap)
    {
        var centered = owner.Left + (owner.Width - editor.Width) / 2;
        Point[] candidates =
        [
            new(owner.Right + gap, owner.Top), new(owner.Left - editor.Width - gap, owner.Top),
            new(centered, owner.Bottom + gap), new(centered, owner.Top - editor.Height - gap)
        ];
        return candidates.Select(point => new Point(
            Math.Clamp(point.X, workArea.Left, Math.Max(workArea.Left, workArea.Right - editor.Width)),
            Math.Clamp(point.Y, workArea.Top, Math.Max(workArea.Top, workArea.Bottom - editor.Height))))
            .MinBy(point =>
            {
                var overlap = Rect.Intersect(owner, new Rect(point, editor));
                return overlap.IsEmpty ? 0 : overlap.Width * overlap.Height;
            });
    }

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

    public static bool IsTopmost(nint window) => (GetWindowLong(window, ExtendedWindowStyle) & TopmostStyle) != 0;

    public static void SetZOrderWithoutActivating(nint window, bool topmost) =>
        SetWindowPos(window, topmost ? -1 : 1, 0, 0, 0, 0, ZOrderOnly);

    public static ForegroundCoverage? ReadForegroundCoverage()
    {
        var window = GetForegroundWindow();
        if (window == 0 || GetWindowThreadProcessId(window, out var processId) == 0 || processId == Environment.ProcessId ||
            !IsWindowVisible(window) || IsIconic(window))
            return null;

        // 最大化的带标题栏窗口不是全屏应用，即使任务栏设置为自动隐藏。
        if (IsZoomed(window) && (GetWindowLong(window, WindowStyle) & Caption) == Caption)
            return null;

        var className = new StringBuilder(64);
        GetClassName(window, className, className.Capacity);
        if (className.ToString() is "Progman" or "WorkerW" or "Shell_TrayWnd" or "Shell_SecondaryTrayWnd" ||
            !GetClientRect(window, out var client) || client.Right <= client.Left || client.Bottom <= client.Top)
            return null;

        var origin = new NativePoint(client.Left, client.Top);
        var end = new NativePoint(client.Right, client.Bottom);
        if (!ClientToScreen(window, ref origin) || !ClientToScreen(window, ref end))
            return null;

        return new ForegroundCoverage(window, new Rect(new Point(origin.X, origin.Y), new Point(end.X, end.Y)));
    }

    public static bool CoversWindowDisplay(nint window, Rect candidate)
    {
        var monitor = MonitorFromWindow(window, 2);
        var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        return monitor != 0 && GetMonitorInfo(monitor, ref info) && CoversScreen(candidate, info.Monitor.AsRect());
    }

    internal static bool CoversScreen(Rect candidate, Rect screen)
    {
        const double pixel = 1;
        return !candidate.IsEmpty && !screen.IsEmpty &&
            candidate.Left <= screen.Left + pixel && candidate.Top <= screen.Top + pixel &&
            candidate.Right >= screen.Right - pixel && candidate.Bottom >= screen.Bottom - pixel;
    }

    public static void ClearFrame(nint window)
    {
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000))
            return;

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

    [DllImport("user32.dll")]
    private static extern nint MonitorFromWindow(nint window, uint flags);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool GetMonitorInfo(nint monitor, ref MonitorInfo info);

    [DllImport("shcore.dll")]
    private static extern int GetDpiForMonitor(nint monitor, int type, out uint x, out uint y);

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(nint window, out NativeRect rect);

    [DllImport("user32.dll")]
    private static extern nint GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(nint window, out uint processId);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassName(nint window, StringBuilder name, int capacity);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowLong(nint window, int index);

    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(nint window);

    [DllImport("user32.dll")]
    private static extern bool IsIconic(nint window);

    [DllImport("user32.dll")]
    private static extern bool IsZoomed(nint window);

    [DllImport("user32.dll")]
    private static extern bool GetClientRect(nint window, out NativeRect rect);

    [DllImport("user32.dll")]
    private static extern bool ClientToScreen(nint window, ref NativePoint point);

    [DllImport("user32.dll")]
    private static extern bool SetWindowPos(nint window, nint after, int x, int y, int width, int height, uint flags);

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(nint window, int attribute, ref uint value, int size);
}
