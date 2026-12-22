using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace PictureViewWidget;

public partial class WidgetWindow : Window
{
    private enum Drag { None, Pan, Box, Map }

    private readonly App _app;
    private readonly AlbumState _album;
    // 分层窗口的零透明度像素会穿透；跨缝命中带只在悬停期间启用。
    private static readonly Brush GapHitBrush = new SolidColorBrush(Color.FromArgb(1, 0, 0, 0));
    private readonly Viewport _viewport = new();
    private readonly DispatcherTimer _slide = new();
    private readonly DispatcherTimer _mapIdle = new() { Interval = TimeSpan.FromMilliseconds(1200) };
    private readonly DispatcherTimer _zoomIdle = new() { Interval = TimeSpan.FromMilliseconds(720) };
    private readonly HashSet<string> _badFiles = new(StringComparer.OrdinalIgnoreCase);
    private AlbumFile[] _files = [];
    private Photo _photo;
    private CancellationTokenSource? _load;
    private AlbumFile? _displayedPhoto;
    private string? _displayedFile => _displayedPhoto?.Name;
    private int _requestedIndex = -1;
    private nint _hwnd;
    private bool _hovered, _canvasHovered, _menuOpen, _dialogOpen, _arranging, _moving, _closed, _startupReady;
    private bool _yieldingToFullscreen;
    private nint _pinnedOverFullscreen;
    private Drag _drag;
    private Point _start, _last, _lastHovered = new(double.NaN, double.NaN);
    private Point? _mapPointer;
    private (Point Pointer, Point Origin)? _middleMove;
    private (Point Pointer, Rect Bounds, Rect WorkArea, double Dpi)? _resize;
    private Rect _box = Rect.Empty;
    private Size? _targetCanvas;
    private int? _previewCornerRadius;
    private AlbumDimensions? _previewSize;
    private AlbumLayout DisplayLayout => _previewSize is { } size ? new(AlbumSizeMode.Custom, size) : _album.Layout;
    private bool ManipulatingWindow => _moving || _middleMove is not null || _resize is not null;

    internal WidgetWindow(App app, AlbumState album)
    {
        _app = app;
        _album = album;
        _photo = _app.Placeholder;
        InitializeComponent();
        Display(_photo, null);
        PhotoToolbar.IsKeyboardFocusWithinChanged += (_, _) => RefreshControls();
        Deactivated += (_, _) => ClosePhotoInfo();
        _slide.Tick += (_, _) => { _slide.Stop(); Navigate(1); };
        _mapIdle.Tick += (_, _) =>
        {
            if (_drag == Drag.None && _mapPointer is null)
                HideMap();
        };
        _zoomIdle.Tick += (_, _) => HideZoom();

        SourceInitialized += (_, _) =>
        {
            _hwnd = new WindowInteropHelper(this).Handle;
            WindowPlacement.ClearFrame(_hwnd);
            Reflow();
        };
        LocationChanged += (_, _) =>
        {
            if (_startupReady && !_arranging && _previewSize is null && !ManipulatingWindow && WindowState == WindowState.Normal)
                RememberAnchor();
        };
        DpiChanged += (_, _) => Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(Reflow));
        Loaded += async (_, _) =>
        {
            if (_startupReady)
                return;
            _startupReady = true;
            Reflow();
            await Reload();
        };
        Activated += (_, _) => _app.MarkActive(_album);
        PreviewKeyDown += OnKeys;
        Closed += (_, _) =>
        {
            _closed = true;
            _load?.Cancel();
            _slide.Stop();
            _mapIdle.Stop();
            _zoomIdle.Stop();
            _app.AlbumClosed(_album);
        };
    }

    private async Task Reload()
    {
        var folder = _album.Folder;
        var recursive = _album.Recursive;
        using var request = BeginLoad();
        _files = [];
        _badFiles.Clear();
        RefreshControls();
        try
        {
            // 先绘制加载提示，再启动后台扫描。
            await Dispatcher.Yield(DispatcherPriority.Background);
            var catalog = await Task.Run(() => AlbumImages.Scan(folder, recursive, request.Token), request.Token);
            request.Token.ThrowIfCancellationRequested();
            _files = AlbumImages.Browsable(catalog, _album.Excluded);
            _badFiles.Clear();
            var initial = Array.FindIndex(_files, file => file.Name.Equals(_album.CurrentFile, StringComparison.OrdinalIgnoreCase));
            await LoadAt(Math.Max(0, initial), 1, request.Token);
        }
        catch (OperationCanceledException) { }
        finally { EndLoad(request); }
    }

    private async void Navigate(int direction)
    {
        if (_files.Length - _badFiles.Count < 2 || _dialogOpen || _menuOpen)
            return;
        var index = Wrap(_requestedIndex + direction, _files.Length);
        using var request = BeginLoad();
        try { await LoadAt(index, direction, request.Token); }
        catch (OperationCanceledException) { }
        finally { EndLoad(request); }
    }

    private async void ExcludeCurrentImage()
    {
        if (_load is not null || _displayedFile is not { } file)
            return;
        var index = Array.FindIndex(_files, entry => entry.Name.Equals(file, StringComparison.OrdinalIgnoreCase));
        if (index < 0 || !_album.Excluded.Add(file))
            return;

        _files = AlbumImages.Browsable(_files, _album.Excluded);
        _album.CurrentFile = null;
        _app.SaveSoon();

        using var request = BeginLoad();
        try { await LoadAt(index, 1, request.Token); }
        catch (OperationCanceledException) { }
        finally { EndLoad(request); }
    }

    private async Task LoadAt(int start, int direction, CancellationToken cancellation)
    {
        if (_files.Length == 0)
        {
            _requestedIndex = -1;
            Display(_app.Placeholder, null);
            return;
        }

        for (var step = 0; step < _files.Length; step++)
        {
            cancellation.ThrowIfCancellationRequested();
            var index = Wrap(start + step * direction, _files.Length);
            var file = _files[index];
            if (_badFiles.Contains(file.Name))
                continue;

            _requestedIndex = index;
            if (string.Equals(_displayedFile, file.Name, StringComparison.OrdinalIgnoreCase) &&
                _photo != _app.Placeholder && _album.CurrentFile == _displayedFile &&
                step > 0)
                return;

            var photo = await Task.Run(() => AlbumImages.Read(file.FullPath, 8192, cancellation), cancellation);
            cancellation.ThrowIfCancellationRequested();
            if (photo is null)
            {
                _badFiles.Add(file.Name);
                continue;
            }

            Display(photo, file);
            _album.CurrentFile = file.Name;
            _app.SaveSoon();
            return;
        }

        _requestedIndex = -1;
        Display(_app.Placeholder, null);
    }

    private CancellationTokenSource BeginLoad()
    {
        _load?.Cancel();
        _slide.Stop();
        _load = new CancellationTokenSource();
        RefreshControls();
        return _load;
    }

    private void EndLoad(CancellationTokenSource request)
    {
        if (_load != request)
            return;
        _load = null;
        if (!_closed)
        {
            UpdatePhotoPosition();
            RefreshControls();
        }
    }

    private void Display(Photo photo, AlbumFile? file)
    {
        CancelDrag();
        _photo = photo;
        _displayedPhoto = file;
        _quarterTurns = file is null ? 0 : _photoTurns.GetValueOrDefault(file.FullPath);
        UpdateLocalizedTitle();
        BitmapSource bitmap = _quarterTurns == 0 ? photo.Bitmap :
            new TransformedBitmap(photo.Bitmap, new RotateTransform(_quarterTurns * 90));
        if (!bitmap.IsFrozen)
            bitmap.Freeze();
        CanvasImage.Source = MapImage.Source = bitmap;
        UpdateEmptyPrompt();
        HideMap();
        HideZoom();
        ApplyPhotoLayout();
    }

    private void ApplyPhotoLayout()
    {
        var layout = DisplayLayout;
        Reflow();
        _viewport.Open(OrientedSize, _album.GetView(_displayedFile, layout.Mode).Turn(_quarterTurns),
            _targetCanvas, fill: layout.FillsCanvas);
        RenderView();
    }

    internal void UpdateLocalizedTitle()
    {
        Title = $"{_app.Text("AppTitle")} · {_album.DisplayName(_app.Text("EmptyAlbum"))}";
        AutomationProperties.SetName(CanvasImage, _displayedFile ?? _app.Text("EmptyImage"));
    }

    private void UpdateEmptyPrompt()
    {
        var empty = _displayedFile is null;
        var loading = empty && _album.HasSource && (!_startupReady || _load is not null);
        EmptyPrompt.Visibility = empty ? Visibility.Visible : Visibility.Collapsed;
        EmptyIcon.Visibility = EmptyHint.Visibility = loading ? Visibility.Collapsed : Visibility.Visible;
        LoadingHint.Visibility = loading ? Visibility.Visible : Visibility.Collapsed;
    }

    private void Reflow()
    {
        if (_hwnd == 0 || _closed || _arranging || ManipulatingWindow || WindowState != WindowState.Normal)
            return;
        var (area, dpi) = WindowPlacement.WorkArea(_album.Anchor);
        var anchor = _album.Anchor ?? new ScreenAnchor(area.Left + area.Width / 2, area.Top + area.Height * .73);
        ApplyBounds(WindowPlacement.Fit(OrientedSize, DisplayLayout, anchor, area, dpi), dpi);
    }

    private void ApplyBounds(Rect target, double dpi)
    {
        _targetCanvas = WindowPlacement.CanvasSize(target, dpi);
        _arranging = true;
        try { WindowPlacement.Apply(_hwnd, target); }
        finally { _arranging = false; }
    }

    private void RememberAnchor()
    {
        if (_hwnd == 0 || WindowPlacement.Bounds(_hwnd) is not { IsEmpty: false } rect)
            return;
        _album.Anchor = WindowPlacement.Anchor(rect, VisualTreeHelper.GetDpi(this).DpiScaleY);
        _app.SaveSoon();
    }

    private void OnCanvasSize(object sender, SizeChangedEventArgs e)
    {
        UpdateSurfaceClip(e.NewSize);
        ArrangePhotoToolbar(e.NewSize.Width);
        _viewport.Resize(e.NewSize);
        RenderView();
        RefreshPhotoToolbar(_files.Length - _badFiles.Count > 1);
    }

    private void UpdateSurfaceClip(Size size)
    {
        var radius = _previewCornerRadius ?? _album.CornerRadius;
        Surface.Clip = radius == 0 ? null : new RectangleGeometry(new Rect(size), radius, radius);
        var inset = Math.Max(4, radius / 4d);
        ResizeGrip.Padding = new Thickness(0, 0, inset, inset);
    }

    private void RenderView()
    {
        Place(CanvasImage, _viewport.ImageBounds);
        if (Minimap.Visibility == Visibility.Visible)
            RenderMap();
    }

    private void OnImageWheel(object sender, MouseWheelEventArgs e)
    {
        if (_drag == Drag.None && !ManipulatingWindow && _viewport.ZoomAt(ClampPoint(e.GetPosition(ImageCanvas)), e.Delta))
        {
            RememberView();
            RenderView();
            ShowZoom();
            WakeMap();
        }
        e.Handled = true;
    }

    private void OnImageDown(object sender, MouseButtonEventArgs e)
    {
        var select = (Keyboard.Modifiers & ModifierKeys.Alt) != 0;
        if (_drag != Drag.None || ManipulatingWindow || (!select && !_viewport.CanPan) || !ImageCanvas.CaptureMouse())
            return;

        BeginImageDrag(e.GetPosition(ImageCanvas), select);
        e.Handled = true;
    }

    internal void BeginImageDrag(Point point, bool select)
    {
        _start = _last = select ? ClampPoint(point) : point;
        _drag = select ? Drag.Box : Drag.Pan;
        _box = select ? new Rect(_start, _start) : Rect.Empty;
        if (select)
            Place(Selection, _box);
        else
            ImageCanvas.Cursor = Cursors.SizeAll;
        RefreshControls();
        WakeMap();
    }

    private void OnImageMove(object sender, MouseEventArgs e)
    {
        if (_drag is Drag.Pan or Drag.Box)
            MoveImageDrag(e.GetPosition(ImageCanvas));
    }

    internal void MoveImageDrag(Point point)
    {
        if (_drag == Drag.Pan)
        {
            _viewport.Pan(point - _last);
            _last = point;
            RenderView();
        }
        else
        {
            _box = new Rect(_start, ClampPoint(point));
            Place(Selection, _box);
        }
        WakeMap();
    }

    private void OnImageUp(object sender, MouseButtonEventArgs e)
    {
        if (_drag is not (Drag.Pan or Drag.Box))
            return;
        var changed = _drag == Drag.Box && _viewport.ZoomTo(new Rect(_start, ClampPoint(e.GetPosition(ImageCanvas))));
        EndDrag(e.MouseDevice);
        if (changed)
            ShowZoom();
        RenderView();
        e.Handled = true;
    }

    private void OnLostCapture(object sender, MouseEventArgs e)
    {
        if (_drag != Drag.None)
            EndDrag(e.MouseDevice);
    }

    private void EndDrag(MouseDevice mouse)
    {
        var onMap = Minimap.IsVisible && new Rect(Minimap.RenderSize).Contains(mouse.GetPosition(Minimap));
        EndDragAt(mouse.GetPosition(Surface), onMap ? mouse.GetPosition(MapCanvas) : null);
    }

    internal void EndDragAt(Point canvasPoint, Point? mapPoint = null)
    {
        CancelDrag();
        SetCanvasHover(new Rect(_viewport.CanvasSize).Contains(canvasPoint));
        _mapPointer = mapPoint;
        WakeMap();
        RefreshControls();
    }

    private void CancelDrag()
    {
        if (_drag == Drag.None)
            return;
        _drag = Drag.None;
        _box = Rect.Empty;
        Selection.Visibility = Visibility.Collapsed;
        ImageCanvas.Cursor = Cursors.Arrow;
        if (ImageCanvas.IsMouseCaptured)
            ImageCanvas.ReleaseMouseCapture();
        if (Minimap.IsMouseCaptured)
            Minimap.ReleaseMouseCapture();
        RememberView();
    }

    private void RememberView()
    {
        if (_previewSize is not null)
            return;
        // 持久化始终使用未旋转的图像坐标，重开挂件也能找回取景中心。
        _album.SaveView(_displayedFile, _viewport.State.Turn(-_quarterTurns));
        if (_displayedFile is not null)
            _app.SaveSoon();
    }

    private void OnSurfaceEnter(object sender, MouseEventArgs e) => SetCanvasHover(true);
    private void OnSurfaceLeave(object sender, MouseEventArgs e) => SetCanvasHover(false);

    private void OnWidgetLeave(object sender, MouseEventArgs e)
    {
        SetCanvasHover(false);
        SetHover(false);
    }

    private void SetCanvasHover(bool hovered)
    {
        if (_canvasHovered == hovered)
            return;
        _canvasHovered = hovered;
        if (hovered)
        {
            SetHover(true);
            WakeMap();
        }
        else
        {
            _lastHovered = new Point(double.NaN, double.NaN);
            if (!ToolbarHasKeyboardFocus && PhotoOverflowMenu?.IsOpen != true)
                PhotoInfo.Visibility = Visibility.Collapsed;
            if (_drag == Drag.None)
                HideMap();
        }
        RefreshControls();
    }

    private void OnSurfaceMove(object sender, MouseEventArgs e)
    {
        var point = e.GetPosition(Surface);
        var inSurface = new Rect(_viewport.CanvasSize).Contains(point);
        SetCanvasHover(inSurface);
        if (inSurface && point != _lastHovered)
        {
            _lastHovered = point;
            if (_drag == Drag.None && _mapPointer is null)
                WakeMap();
        }
    }

    private void SetHover(bool hovered)
    {
        if (_hovered == hovered)
            return;
        _hovered = hovered;
        FooterBridge.Background = hovered ? GapHitBrush : null;
        FooterBridge.IsHitTestVisible = hovered;
        Footer.IsHitTestVisible = hovered;
        Footer.IsEnabled = hovered;
        Fade(Footer, hovered ? 1 : 0);
        if (!hovered)
        {
            ConcealCloseDot();
            if (_drag == Drag.None)
                HideMap();
        }
        else
            WakeMap();
        RefreshControls();
    }

    private void RefreshControls()
    {
        UpdateEmptyPrompt();
        var hasNext = _files.Length - _badFiles.Count > 1;
        RefreshPhotoToolbar(hasNext);
        var showResizeGrip = _canvasHovered || _resize is not null;
        ResizeGrip.IsHitTestVisible = showResizeGrip;
        ResizeGrip.IsEnabled = showResizeGrip;
        Fade(ResizeGrip, showResizeGrip ? 1 : 0);
        var interacting = _hovered || _drag != Drag.None || ManipulatingWindow || _dialogOpen || _menuOpen ||
            PhotoInfo.Visibility == Visibility.Visible || PhotoOverflowMenu?.IsOpen == true ||
            (ToolbarHasKeyboardFocus && PhotoToolbar.IsHitTestVisible);
        PausedNotice.Visibility = interacting && _album.Play && hasNext ? Visibility.Visible : Visibility.Collapsed;
        _slide.Stop();
        if (hasNext && _album.Play && !interacting && _load is null)
        {
            _slide.Interval = TimeSpan.FromSeconds(_album.Seconds);
            _slide.Start();
        }
    }

    private void ShowZoom()
    {
        ZoomText.Text = UiText.ScalePercent(_viewport.Scale * VisualTreeHelper.GetDpi(this).DpiScaleX);
        EmptyPromptContent.Visibility = Visibility.Hidden;
        Fade(ZoomBadge, 1);
        _zoomIdle.Stop();
        _zoomIdle.Start();
    }

    private void HideZoom()
    {
        _zoomIdle.Stop();
        if (EmptyPrompt.Visibility == Visibility.Visible)
        {
            ZoomBadge.BeginAnimation(OpacityProperty, null);
            ZoomBadge.Opacity = 0;
        }
        else
            Fade(ZoomBadge, 0);
        EmptyPromptContent.Visibility = Visibility.Visible;
    }

    private void WakeMap()
    {
        if (PhotoInfo.Visibility == Visibility.Visible || (_drag != Drag.Box && ((!_canvasHovered && _drag == Drag.None) ||
            !_viewport.ShowMinimap(VisualTreeHelper.GetDpi(this).DpiScaleX))))
        {
            HideMap();
            return;
        }
        Minimap.Visibility = Visibility.Visible;
        RenderMap();
        _mapIdle.Stop();
        if (_drag == Drag.None && _mapPointer is null)
            _mapIdle.Start();
    }

    private void OnMapMove(object sender, MouseEventArgs e)
    {
        if (_drag is Drag.None or Drag.Map)
            TrackMap(e.GetPosition(MapCanvas), _drag == Drag.Map);
    }

    private void OnMapLeave(object sender, MouseEventArgs e)
    {
        if (_drag != Drag.None)
            return;
        _mapPointer = null;
        if (Minimap.IsVisible)
            WakeMap();
    }

    private void OnMapDown(object sender, MouseButtonEventArgs e)
    {
        if (_drag != Drag.None || ManipulatingWindow)
            return;
        if (Minimap.CaptureMouse())
            _drag = Drag.Map;
        RefreshControls();
        TrackMap(e.GetPosition(MapCanvas), true);
        e.Handled = true;
    }

    private void OnMapUp(object sender, MouseButtonEventArgs e)
    {
        if (_drag != Drag.Map)
            return;
        TrackMap(e.GetPosition(MapCanvas), true);
        EndDrag(e.MouseDevice);
        e.Handled = true;
    }

    internal void TrackMap(Point point, bool commit)
    {
        _mapPointer = point;
        if (commit && _viewport.CenterOn(MapToSource(point)))
        {
            RenderView();
            if (_drag == Drag.None)
                RememberView();
        }
        WakeMap();
    }

    private Point MapToSource(Point point) => new(point.X * _viewport.ImageSize.Width / MapCanvas.Width,
        point.Y * _viewport.ImageSize.Height / MapCanvas.Height);

    private void RenderMap()
    {
        var source = _viewport.ImageSize;
        var mapHeight = Math.Clamp(Math.Min(_viewport.CanvasSize.Height / 2 - 42,
            _viewport.CanvasSize.Height - Minimap.Margin.Bottom - 10), 16, 118);
        var factor = Math.Min(144 / source.Width, mapHeight / source.Height);
        MapCanvas.Width = Math.Max(1, source.Width * factor);
        MapCanvas.Height = Math.Max(1, source.Height * factor);
        Place(MapImage, new Rect(0, 0, MapCanvas.Width, MapCanvas.Height));
        var scale = new Vector(MapCanvas.Width / source.Width, MapCanvas.Height / source.Height);
        var visible = Project(_viewport.VisibleSource, scale);
        Place(MapCurrentOutline, visible);
        Place(MapCurrent, visible);
        Place(MapSelection, _drag == Drag.Box ? Project(_viewport.ToSource(_box), scale) : Rect.Empty);
        Place(MapPreview, _mapPointer is { } point && _drag is (Drag.None or Drag.Map)
            ? Project(_viewport.PreviewAt(MapToSource(point)), scale) : Rect.Empty);
    }

    private void HideMap()
    {
        _mapIdle.Stop();
        _mapPointer = null;
        Minimap.Visibility = Visibility.Collapsed;
    }

    private void OnGripEnter(object sender, MouseEventArgs e)
    {
        GripZone.Background = Brushes.Transparent;
        CloseDot.Visibility = Visibility.Visible;
        SetGripThickness(7);
    }

    private void OnGripLeave(object sender, MouseEventArgs e) => ConcealCloseDot();

    private void ConcealCloseDot()
    {
        CloseDot.Visibility = Visibility.Hidden;
        GripZone.Background = null;
        SetGripThickness(5);
    }

    private void SetGripThickness(double target)
    {
        var current = GripLine.Height;
        GripLine.BeginAnimation(HeightProperty, null);
        GripLine.Height = target;
        if (Math.Abs(current - target) > 0.01)
            GripLine.BeginAnimation(HeightProperty, new DoubleAnimation(current, target, TimeSpan.FromMilliseconds(110))
            { FillBehavior = FillBehavior.Stop });
    }

    private void OnGripDown(object sender, MouseButtonEventArgs e)
    {
        if (Mouse.LeftButton != MouseButtonState.Pressed || _drag != Drag.None || ManipulatingWindow)
            return;

        _moving = true;
        RefreshControls();
        try { DragMove(); }
        finally
        {
            _moving = false;
            RememberAnchor();
            RefreshControls();
        }
        e.Handled = true;
    }

    private void OnWidgetDown(object sender, MouseButtonEventArgs e)
    {
        if (_toolbarKeyboard)
        {
            _toolbarKeyboard = false;
            RefreshControls();
        }
        if (!PhotoToolbar.IsMouseOver && !PhotoInfo.IsMouseOver)
            ClosePhotoInfo();
        if (e.ChangedButton != MouseButton.Middle || ManipulatingWindow || _drag != Drag.None || !WidgetRoot.CaptureMouse())
            return;
        BeginMiddleMove(ScreenPointer(e.MouseDevice));
        e.Handled = true;
    }

    private void OnWidgetMove(object sender, MouseEventArgs e)
    {
        if (_middleMove is null)
            return;
        MoveWithMiddleButton(ScreenPointer(e.MouseDevice));
        e.Handled = true;
    }

    private void OnWidgetUp(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Middle || _middleMove is null)
            return;
        MoveWithMiddleButton(ScreenPointer(e.MouseDevice));
        EndMiddleMove();
        e.Handled = true;
    }

    private void OnWidgetLostCapture(object sender, MouseEventArgs e)
    {
        if (ReferenceEquals(e.OriginalSource, WidgetRoot))
            EndMiddleMove();
    }

    internal void BeginMiddleMove(Point pointer)
    {
        var bounds = WindowPlacement.Bounds(_hwnd);
        if (bounds.IsEmpty)
        {
            if (WidgetRoot.IsMouseCaptured)
                WidgetRoot.ReleaseMouseCapture();
            return;
        }
        _middleMove = (pointer, bounds.TopLeft);
        WidgetRoot.Cursor = Cursors.SizeAll;
        RefreshControls();
    }

    internal void MoveWithMiddleButton(Point pointer)
    {
        if (_middleMove is { } drag)
            WindowPlacement.Move(_hwnd, drag.Origin + (pointer - drag.Pointer));
    }

    internal void EndMiddleMove()
    {
        if (_middleMove is null)
            return;
        _middleMove = null;
        WidgetRoot.Cursor = null;
        if (WidgetRoot.IsMouseCaptured)
            WidgetRoot.ReleaseMouseCapture();
        RememberAnchor();
        RefreshControls();
    }

    private void OnResizeStarted(object sender, DragStartedEventArgs e)
    {
        if (!BeginResize(ScreenPointer(Mouse.PrimaryDevice)))
            ResizeGrip.CancelDrag();
    }

    private void OnResizeDelta(object sender, DragDeltaEventArgs e) => ResizeTo(ScreenPointer(Mouse.PrimaryDevice));
    private void OnResizeCompleted(object sender, DragCompletedEventArgs e) => EndResize();

    internal bool BeginResize(Point pointer)
    {
        if (ManipulatingWindow || _drag != Drag.None || WindowPlacement.Bounds(_hwnd) is not { IsEmpty: false } bounds)
            return false;
        var (work, dpi) = WindowPlacement.WorkArea(new ScreenAnchor(bounds.Left + bounds.Width / 2, bounds.Top + bounds.Height / 2));
        _resize = (pointer, bounds, work, dpi);
        RefreshControls();
        return true;
    }

    internal void ResizeTo(Point pointer)
    {
        if (_resize is not { } drag)
            return;
        var delta = pointer - drag.Pointer;
        var layout = _album.Layout;
        var width = (drag.Bounds.Width + delta.X) / drag.Dpi;
        var height = (drag.Bounds.Height + delta.Y) / drag.Dpi - WindowPlacement.DockHeight;
        var target = WindowPlacement.ResizeFromCorner(OrientedSize, layout with { Dimensions = new(width, height) },
            drag.Bounds.TopLeft, drag.WorkArea, drag.Dpi);
        var canvas = WindowPlacement.CanvasSize(target, drag.Dpi);
        _album.Sizes[layout.Mode] = new AlbumDimensions(canvas.Width, layout.Mode == AlbumSizeMode.Custom ? canvas.Height : layout.Dimensions.Height).Normalize();
        ApplyBounds(target, drag.Dpi);
    }

    internal void EndResize()
    {
        if (_resize is null)
            return;
        _resize = null;
        RememberAnchor();
        RefreshControls();
    }

    private Point ScreenPointer(MouseDevice mouse) => WidgetRoot.PointToScreen(mouse.GetPosition(WidgetRoot));

    private void OnPrevious(object sender, RoutedEventArgs e) => Navigate(-1);
    private void OnNext(object sender, RoutedEventArgs e) => Navigate(1);
    private void OnCloseDot(object sender, RoutedEventArgs e) => Close();

    internal bool IsDialogOpen => _dialogOpen;

    internal bool ShowConfirmation(string title, string question, string action) =>
        ShowOwnedDialog(() => new ConfirmationDialog(this, title, question, action));

    internal bool ShowOwnedDialog(Func<Window> createDialog)
    {
        if (_closed || _dialogOpen)
            return false;

        _dialogOpen = true;
        RefreshControls();
        try { return createDialog().ShowDialog() == true; }
        finally
        {
            _dialogOpen = false;
            if (!_closed && !_app.IsExiting)
                RefreshControls();
        }
    }

    private void RemoveWidget()
    {
        if (_closed || _dialogOpen || ManipulatingWindow)
            return;

        if (!_album.HasSource || ShowConfirmation(_app.Text("RemoveWidget"),
            _app.Text("RemoveWidgetQuestion", _album.DisplayName(_app.Text("EmptyAlbum"))), _app.Text("RemoveWidgetConfirm")))
            _app.RemoveAlbum(_album);
    }

    private void OnMenuOpening(object sender, ContextMenuEventArgs e)
    {
        _menuOpen = true;
        RefreshControls();

        var menu = Surface.ContextMenu;
        menu.Items.Clear();
        menu.Items.Add(MenuCommand(_app.Text("SelectFolder") + "…", null, ChooseAlbumFolder));
        menu.Items.Add(MenuCommand(_app.Text("SettingsTitle") + "…", "Ctrl+,", EditAlbum));
        menu.Items.Add(MenuCommand(_app.Text("NewWidget"), "Ctrl+N", () => _app.NewAlbum()));
        var albums = new MenuItem { Header = _app.Text("OpenSaved") };
        foreach (var album in _app.SavedAlbums)
            albums.Items.Add(MenuCommand(_app.SavedAlbumLabel(album, _album.Id), null, () => _app.OpenAlbum(album)));
        albums.IsEnabled = albums.Items.Count > 0;
        menu.Items.Add(albums);
        menu.Items.Add(new Separator());
        menu.Items.Add(MenuCommand(_app.Text("Rescan"), null, async () => await Reload()));
        menu.Items.Add(MenuCommand(_app.Text("ResetView"), "Home", ResetView));
        var exclude = MenuCommand(_app.Text("ExcludeCurrentImage"), null, ExcludeCurrentImage);
        exclude.IsEnabled = _displayedFile is not null && _load is null;
        menu.Items.Add(exclude);
        menu.Items.Add(CreateSizeMenu());
        menu.Items.Add(CreateAppearanceMenu());
        menu.Items.Add(CreateTopmostMenu());
        menu.Items.Add(new Separator());
        var languages = new MenuItem { Header = _app.Text("LanguageMenu") };
        foreach (var (language, name) in UiText.Languages)
        {
            var item = MenuCommand(name, null, () => _app.SetLanguage(language));
            item.IsCheckable = true;
            item.IsChecked = _app.Language == language;
            languages.Items.Add(item);
        }
        menu.Items.Add(languages);
        menu.Items.Add(MenuCommand(_app.Text("About") + "…", null, () => _app.ShowAbout(this)));
        menu.Items.Add(new Separator());
        menu.Items.Add(MenuCommand(_app.Text("RemoveWidget") + (_album.HasSource ? "…" : ""), null, RemoveWidget));
        menu.Items.Add(MenuCommand(_app.Text("CloseWidget"), "Ctrl+W", Close));
        menu.Items.Add(MenuCommand(_app.Text("ExitKeep"), null, () => _app.ConfirmExit(this)));
    }

    private MenuItem CreateSizeMenu()
    {
        var menu = new MenuItem { Header = _app.Text("SizeModeMenu") };
        (AlbumSizeMode Mode, string Label)[] modes =
        [
            (AlbumSizeMode.Picture, "SizeModePicture"), (AlbumSizeMode.Square, "SizeModeSquare"),
            (AlbumSizeMode.Landscape, "SizeModeLandscape"), (AlbumSizeMode.Portrait, "SizeModePortrait")
        ];
        foreach (var (mode, label) in modes)
        {
            var item = MenuCommand(_app.Text(label), null, () => SetSizeMode(mode));
            item.IsCheckable = true;
            item.IsChecked = _album.SizeMode == mode;
            menu.Items.Add(item);
        }
        var custom = MenuCommand(_app.Text("SizeModeCustom") + "…", null, EditCustomSize);
        custom.IsCheckable = true;
        custom.IsChecked = _album.SizeMode == AlbumSizeMode.Custom;
        menu.Items.Add(custom);
        return menu;
    }

    private void SetSizeMode(AlbumSizeMode mode)
    {
        if (_album.SizeMode == mode)
            return;

        CancelDrag();
        _album.SizeMode = mode;
        Display(_photo, _displayedPhoto);
        _app.SaveSoon();
    }

    private void EditCustomSize()
    {
        if (_dialogOpen || ManipulatingWindow || _closed)
            return;

        CancelDrag();
        _dialogOpen = true;
        RefreshControls();
        HideMap();
        HideZoom();
        try
        {
            var (area, dpi) = WindowPlacement.WorkArea(_album.Anchor);
            var canvas = _viewport.CanvasSize;
            var initial = _album.Sizes.GetValueOrDefault(AlbumSizeMode.Custom, new AlbumDimensions(canvas.Width, canvas.Height));
            var dialog = new CustomSizeDialog(this, _app, initial, area, dpi, size =>
            {
                _previewSize = size;
                ApplyPhotoLayout();
            });
            if (dialog.ShowDialog() == true)
            {
                _album.Sizes[AlbumSizeMode.Custom] = dialog.Value;
                _album.SizeMode = AlbumSizeMode.Custom;
                _app.SaveSoon();
            }
        }
        finally
        {
            if (!_closed)
            {
                _previewSize = null;
                ApplyPhotoLayout();
            }
            _dialogOpen = false;
            if (!_closed)
            {
                SetCanvasHover(Surface.IsMouseOver);
                SetHover(WidgetRoot.IsMouseOver);
                RefreshControls();
            }
        }
    }

    private MenuItem CreateAppearanceMenu()
    {
        var menu = new MenuItem { Header = _app.Text("AppearanceMenu") };
        (int Radius, string Label)[] presets = [(0, "SquareCorners"), (8, "SmallCorners"), (20, "LargeCorners")];
        foreach (var (radius, label) in presets)
        {
            var item = MenuCommand(_app.Text(label), null, () => SetCornerRadius(radius));
            item.IsCheckable = true;
            item.IsChecked = _album.CornerRadius == radius;
            menu.Items.Add(item);
        }
        menu.Items.Add(new Separator());
        var custom = MenuCommand(_app.Text("CustomCorners") + "…", null, EditCornerRadius);
        custom.IsCheckable = true;
        custom.IsChecked = !presets.Any(preset => preset.Radius == _album.CornerRadius);
        menu.Items.Add(custom);
        return menu;
    }

    private void SetCornerRadius(int radius)
    {
        if (_album.CornerRadius == radius)
            return;
        _album.CornerRadius = radius;
        UpdateSurfaceClip(Surface.RenderSize);
        _app.SaveSoon();
    }

    private void EditCornerRadius()
    {
        _dialogOpen = true;
        RefreshControls();
        try
        {
            var dialog = new CornerRadiusDialog(this, _album.CornerRadius, radius =>
            {
                _previewCornerRadius = radius;
                UpdateSurfaceClip(Surface.RenderSize);
            });
            if (dialog.ShowDialog() == true)
                SetCornerRadius(dialog.Value);
        }
        finally
        {
            _previewCornerRadius = null;
            UpdateSurfaceClip(Surface.RenderSize);
            _dialogOpen = false;
            SetCanvasHover(Surface.IsMouseOver);
            SetHover(WidgetRoot.IsMouseOver);
            RefreshControls();
        }
    }

    internal MenuItem CreateTopmostMenu()
    {
        var menu = new MenuItem { Header = _app.Text("TopmostMenu") };
        var enable = new MenuItem
        {
            Header = _app.Text("TopmostEnabled"), IsCheckable = true,
            IsChecked = _album.AlwaysOnTop, StaysOpenOnClick = true
        };
        var fullscreen = new MenuItem
        {
            Header = _app.Text("TopmostDuringFullscreen"), IsCheckable = true,
            IsChecked = _album.AlwaysOnTopInFullscreen, IsEnabled = _album.AlwaysOnTop, StaysOpenOnClick = true
        };
        enable.Click += (_, _) =>
        {
            _album.AlwaysOnTop = fullscreen.IsEnabled = enable.IsChecked;
            _app.UpdateTopmostWindows();
            _app.SaveSoon();
        };
        fullscreen.Click += (_, _) =>
        {
            _album.AlwaysOnTopInFullscreen = fullscreen.IsChecked;
            _app.UpdateTopmostWindows();
            _app.SaveSoon();
        };
        menu.Items.Add(enable);
        menu.Items.Add(fullscreen);
        return menu;
    }

    internal bool WantsTopmost => _album.AlwaysOnTop;

    internal void ApplyTopmostPolicy(ForegroundCoverage? foreground)
    {
        if (_hwnd == 0 || _closed)
            return;

        var fullscreen = WantsTopmost && foreground is { } active && WindowPlacement.CoversWindowDisplay(_hwnd, active.ClientBounds)
            ? active.Window : 0;
        var shouldYield = fullscreen != 0 && !_album.AlwaysOnTopInFullscreen;
        var topmost = WantsTopmost && !shouldYield;
        if (Topmost != topmost)
            Topmost = topmost;

        // WPF 的 Topmost 属性不会跟踪系统直接调整的窗口层级。
        if (shouldYield && (!_yieldingToFullscreen || WindowPlacement.IsTopmost(_hwnd)))
            WindowPlacement.SetZOrderWithoutActivating(_hwnd, topmost: false);
        else if (topmost && (!WindowPlacement.IsTopmost(_hwnd) || (fullscreen != 0 && _pinnedOverFullscreen != fullscreen)))
            WindowPlacement.SetZOrderWithoutActivating(_hwnd, topmost: true);

        _yieldingToFullscreen = shouldYield;
        _pinnedOverFullscreen = topmost ? fullscreen : 0;
    }

    private async void ChooseAlbumFolder()
    {
        _dialogOpen = true;
        RefreshControls();
        string? folder;
        try { folder = _app.SelectFolder(this, _album.Folder); }
        finally { _dialogOpen = false; }
        SetCanvasHover(Surface.IsMouseOver);
        SetHover(WidgetRoot.IsMouseOver);
        if (folder is null)
        {
            RefreshControls();
            return;
        }
        var sameFolder = string.Equals(_album.Folder, folder, StringComparison.OrdinalIgnoreCase);
        _album.SetSource(folder, _album.Recursive, sameFolder ? _album.Excluded : []);
        _app.MarkActive(_album);
        _app.SaveSoon();
        await Reload();
    }

    private void OnMenuClosing(object sender, ContextMenuEventArgs e)
    {
        _menuOpen = false;
        SetCanvasHover(Surface.IsMouseOver);
        SetHover(WidgetRoot.IsMouseOver);
        RefreshControls();
    }

    internal async void EditAlbum()
    {
        _dialogOpen = true;
        RefreshControls();
        var dialog = new AlbumSettingsWindow(_app, _album) { Owner = this };
        var saved = dialog.ShowDialog() == true;
        _dialogOpen = false;
        SetCanvasHover(Surface.IsMouseOver);
        SetHover(WidgetRoot.IsMouseOver);
        if (saved)
        {
            _app.MarkActive(_album);
            _app.SaveSoon();
        }
        if (saved || dialog.FilesRecycled)
            await Reload();
        else
            RefreshControls();
    }

    private void OnKeys(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Tab)
        {
            _toolbarKeyboard = true;
            RefreshControls();
            return;
        }
        if (Keyboard.Modifiers == ModifierKeys.None)
        {
            switch (e.Key)
            {
                case Key.Left: Navigate(-1); break;
                case Key.Right: Navigate(1); break;
                case Key.Home: ResetView(); break;
                case Key.Escape when _drag != Drag.None: EndDrag(Mouse.PrimaryDevice); break;
                case Key.Escape when PhotoInfo.Visibility == Visibility.Visible: ClosePhotoInfo(); break;
                default: return;
            }
        }
        else if (Keyboard.Modifiers == ModifierKeys.Control)
        {
            switch (e.Key)
            {
                case Key.N: _app.NewAlbum(); break;
                case Key.OemComma: EditAlbum(); break;
                case Key.W: Close(); break;
                default: return;
            }
        }
        else
            return;
        e.Handled = true;
    }

    private void ResetView()
    {
        _viewport.Reset();
        RememberView();
        RenderView();
        WakeMap();
        ShowZoom();
    }

    private Point ClampPoint(Point point) => new(Math.Clamp(point.X, 0, _viewport.CanvasSize.Width),
        Math.Clamp(point.Y, 0, _viewport.CanvasSize.Height));

    private static int Wrap(int index, int count) => (index + count) % count;

    private static Rect Project(Rect rect, Vector scale) => rect.IsEmpty ? rect :
        new Rect(rect.X * scale.X, rect.Y * scale.Y, rect.Width * scale.X, rect.Height * scale.Y);

    private static void Place(FrameworkElement element, Rect rect)
    {
        element.Visibility = rect.IsEmpty ? Visibility.Collapsed : Visibility.Visible;
        if (rect.IsEmpty)
            return;
        Canvas.SetLeft(element, rect.X);
        Canvas.SetTop(element, rect.Y);
        element.Width = rect.Width;
        element.Height = rect.Height;
    }

    private static void Fade(UIElement element, double target)
    {
        var current = element.Opacity;
        element.BeginAnimation(OpacityProperty, null);
        element.Opacity = target;
        if (Math.Abs(current - target) > 0.01)
            element.BeginAnimation(OpacityProperty, new DoubleAnimation(current, target, TimeSpan.FromMilliseconds(140))
            { FillBehavior = FillBehavior.Stop });
    }

    private static MenuItem MenuCommand(string header, string? shortcut, Action run)
    {
        var item = new MenuItem { Header = header, InputGestureText = shortcut ?? "" };
        item.Click += (_, _) => run();
        return item;
    }
}
