using System.ComponentModel;
using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace PictureViewWidget;

public partial class WidgetWindow : Window
{
    private enum Drag { None, Pan, Box }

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
    private string? _displayedFile;
    private int _requestedIndex = -1;
    private nint _hwnd;
    private bool _hovered, _canvasHovered, _menuOpen, _dialogOpen, _arranging, _moving, _closed, _startupReady;
    private Drag _drag;
    private Point _start, _last, _lastHovered = new(double.NaN, double.NaN);
    private Rect _box = Rect.Empty;
    private Size? _targetCanvas;

    internal WidgetWindow(App app, AlbumState album)
    {
        _app = app;
        _album = album;
        _photo = _app.Placeholder;
        InitializeComponent();
        Display(_photo, null);
        _slide.Tick += (_, _) => { _slide.Stop(); Navigate(1); };
        _mapIdle.Tick += (_, _) => HideMap();
        _zoomIdle.Tick += (_, _) => HideZoom();

        SourceInitialized += (_, _) =>
        {
            _hwnd = new WindowInteropHelper(this).Handle;
            WindowPlacement.ClearFrame(_hwnd);
            Reflow();
        };
        LocationChanged += (_, _) =>
        {
            if (_startupReady && !_arranging && !_moving && WindowState == WindowState.Normal)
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
        Closing += OnClosing;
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

            Display(photo, file.Name);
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
        return _load;
    }

    private void EndLoad(CancellationTokenSource request)
    {
        if (_load != request)
            return;
        _load = null;
        if (!_closed)
            RefreshControls();
    }

    private void Display(Photo photo, string? file)
    {
        CancelDrag();
        _photo = photo;
        _displayedFile = file;
        UpdateLocalizedTitle();
        CanvasImage.Source = photo.Bitmap;
        MapImage.Source = photo.Bitmap;
        UpdateEmptyPrompt();
        HideMap();
        HideZoom();
        Reflow();
        _viewport.Open(photo.OriginalSize, _album.GetView(file), _targetCanvas);
        RenderView();
    }

    internal void UpdateLocalizedTitle()
    {
        Title = $"{_app.Text("AppTitle")} · {_album.DisplayName(_app.Text("EmptyAlbum"))}";
        AutomationProperties.SetName(CanvasImage, _displayedFile ?? _app.Text("EmptyImage"));
    }

    private void UpdateEmptyPrompt() => EmptyPrompt.Visibility =
        _displayedFile is null && (_load is null || string.IsNullOrWhiteSpace(_album.Folder))
            ? Visibility.Visible : Visibility.Collapsed;

    private void Reflow()
    {
        if (_hwnd == 0 || _closed || _arranging || WindowState != WindowState.Normal)
            return;
        var (area, dpi) = WindowPlacement.WorkArea(_album.Anchor);
        var anchor = _album.Anchor ?? new ScreenAnchor(area.Left + area.Width / 2, area.Top + area.Height * .73);
        var target = WindowPlacement.Fit(_photo.OriginalSize, _album.Width, anchor, area, dpi);
        _targetCanvas = new Size(target.Width / dpi, Math.Max(1, target.Height / dpi - WindowPlacement.DockHeight));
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
        _viewport.Resize(e.NewSize);
        RenderView();
    }

    private void RenderView()
    {
        Place(CanvasImage, _viewport.ImageBounds);
        if (Minimap.Visibility == Visibility.Visible)
            RenderMap();
    }

    private void OnImageWheel(object sender, MouseWheelEventArgs e)
    {
        if (_drag == Drag.None && _viewport.ZoomAt(ClampPoint(e.GetPosition(ImageCanvas)), e.Delta))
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
        if (!select && !_viewport.CanPan)
            return;
        _start = _last = ClampPoint(e.GetPosition(ImageCanvas));
        _drag = select ? Drag.Box : Drag.Pan;
        _box = select ? new Rect(_start, _start) : Rect.Empty;
        if (!ImageCanvas.CaptureMouse())
        {
            CancelDrag();
            return;
        }
        if (select)
            Place(Selection, _box);
        else
            ImageCanvas.Cursor = Cursors.SizeAll;
        WakeMap();
        e.Handled = true;
    }

    private void OnImageMove(object sender, MouseEventArgs e)
    {
        if (_drag == Drag.None)
            return;

        var point = ClampPoint(e.GetPosition(ImageCanvas));
        if (_drag == Drag.Pan)
        {
            _viewport.Pan(point - _last);
            _last = point;
            RenderView();
        }
        else
        {
            _box = new Rect(_start, point);
            Place(Selection, _box);
        }
        WakeMap();
    }

    private void OnImageUp(object sender, MouseButtonEventArgs e)
    {
        if (_drag == Drag.None)
            return;
        var changed = _drag == Drag.Box && _viewport.ZoomTo(new Rect(_start, ClampPoint(e.GetPosition(ImageCanvas))));
        CancelDrag();
        if (changed)
            ShowZoom();
        RenderView();
        WakeMap();
        e.Handled = true;
    }

    private void OnLostCapture(object sender, MouseEventArgs e)
    {
        CancelDrag();
        WakeMap();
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
        RememberView();
    }

    private void RememberView()
    {
        _album.SaveView(_displayedFile, _viewport.State);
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
        else if (_drag != Drag.Box)
        {
            _lastHovered = new Point(double.NaN, double.NaN);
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
            if (_drag != Drag.Box)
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
        var showNavigation = _canvasHovered && hasNext;
        Navigation.IsHitTestVisible = showNavigation;
        Navigation.IsEnabled = showNavigation;
        Fade(Navigation, showNavigation ? 1 : 0);
        PauseDot.Visibility = _hovered && _album.Play && hasNext ? Visibility.Visible : Visibility.Hidden;
        _slide.Stop();
        if (hasNext && _album.Play && !_hovered && !_dialogOpen && !_menuOpen && _load is null)
        {
            _slide.Interval = TimeSpan.FromSeconds(_album.Seconds);
            _slide.Start();
        }
    }

    private void ShowZoom()
    {
        var percent = _viewport.Scale * VisualTreeHelper.GetDpi(this).DpiScaleX * 100;
        ZoomText.Text = percent.ToString(percent < 1 ? "0.0" : "0", CultureInfo.InvariantCulture) + "%";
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
        if (_drag != Drag.Box && (!_canvasHovered || !_viewport.ShowMinimap(VisualTreeHelper.GetDpi(this).DpiScaleX)))
        {
            HideMap();
            return;
        }
        Minimap.Visibility = Visibility.Visible;
        RenderMap();
        _mapIdle.Stop();
        if (_drag != Drag.Box)
            _mapIdle.Start();
    }

    private void RenderMap()
    {
        var source = _viewport.ImageSize;
        var mapHeight = Math.Clamp(_viewport.CanvasSize.Height / 2 - 42, 16, 91);
        var factor = Math.Min(111 / source.Width, mapHeight / source.Height);
        MapCanvas.Width = Math.Max(1, source.Width * factor);
        MapCanvas.Height = Math.Max(1, source.Height * factor);
        Place(MapImage, new Rect(0, 0, MapCanvas.Width, MapCanvas.Height));
        var visible = Project(_viewport.VisibleSource, factor);
        Place(MapCurrentOutline, visible);
        Place(MapCurrent, visible);

        var preview = _drag == Drag.Box ? _viewport.ToSource(_box) : new Rect(source);
        var marker = Project(preview, factor);
        if (_drag != Drag.Box && marker.Width > 4 && marker.Height > 4)
            marker.Inflate(-2, -2);
        Place(MapPreview, marker);
    }

    private void HideMap()
    {
        _mapIdle.Stop();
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
        if (Mouse.LeftButton != MouseButtonState.Pressed)
            return;

        _moving = true;
        try { DragMove(); }
        finally
        {
            _moving = false;
            RememberAnchor();
        }
        e.Handled = true;
    }

    private void OnGripWheel(object sender, MouseWheelEventArgs e)
    {
        var (work, dpi) = WindowPlacement.WorkArea(_album.Anchor);
        var width = Math.Min(_album.Width, work.Width / dpi) * Math.Pow(1.09, e.Delta / 120d);
        _album.Width = Math.Clamp(width, Math.Min(240, work.Width / dpi), work.Width / dpi);
        Reflow();
        _app.SaveSoon();
        e.Handled = true;
    }

    private void OnPrevious(object sender, RoutedEventArgs e) => Navigate(-1);
    private void OnNext(object sender, RoutedEventArgs e) => Navigate(1);
    private void OnCloseDot(object sender, RoutedEventArgs e) => Close();

    private void OnClosing(object? sender, CancelEventArgs e)
    {
        if (_app.IsExiting)
            return;
        _dialogOpen = true;
        RefreshControls();
        e.Cancel = MessageBox.Show(this, _app.Text("CloseQuestion"), _app.Text("CloseTitle"),
            MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes;
        _dialogOpen = false;
        if (e.Cancel)
            RefreshControls();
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
        foreach (var album in _app.Albums)
            if (album.Id != _album.Id)
                albums.Items.Add(MenuCommand(album.DisplayName(_app.Text("EmptyAlbum")), null, () => _app.OpenAlbum(album)));
        albums.IsEnabled = albums.Items.Count > 0;
        menu.Items.Add(albums);
        menu.Items.Add(new Separator());
        menu.Items.Add(MenuCommand(_app.Text("Rescan"), null, async () => await Reload()));
        menu.Items.Add(MenuCommand(_app.Text("ResetView"), "Home", ResetView));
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
        menu.Items.Add(MenuCommand(_app.Text("ExitKeep"), null, _app.ExitKeepingAlbums));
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

    private async void EditAlbum()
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
            _app.SaveSoon();
            await Reload();
        }
        else
            RefreshControls();
    }

    private void OnKeys(object sender, KeyEventArgs e)
    {
        if (Keyboard.Modifiers == ModifierKeys.None)
        {
            switch (e.Key)
            {
                case Key.Left: Navigate(-1); break;
                case Key.Right: Navigate(1); break;
                case Key.Home: ResetView(); break;
                case Key.Escape when _drag != Drag.None: CancelDrag(); WakeMap(); break;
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

    private static Rect Project(Rect rect, double factor) => rect.IsEmpty ? rect :
        new Rect(rect.X * factor, rect.Y * factor, rect.Width * factor, rect.Height * factor);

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
