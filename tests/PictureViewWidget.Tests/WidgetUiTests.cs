using System.ComponentModel;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using ImageMagick;
using Forms = System.Windows.Forms;

namespace PictureViewWidget.Tests;

public sealed class WidgetUiTests
{
    [Fact]
    public async Task WpfWheelGripOverlaysSlideshowAndPhotoMemoryWorkTogether()
    {
        var directory = Directory.CreateTempSubdirectory("picture-view-ui-").FullName;
        Directory.CreateDirectory(Path.Combine(directory, "photos"));
        var folder = Path.Combine(directory, "photos");
        using (var landscape = new MagickImage(MagickColors.DarkGreen, 960, 640))
            landscape.Write(Path.Combine(folder, "01.webp"), MagickFormat.WebP);
        using (var portrait = new MagickImage(MagickColors.Coral, 480, 720))
            portrait.Write(Path.Combine(folder, "02.png"), MagickFormat.Png);
        File.WriteAllBytes(Path.Combine(folder, "03-broken.png"), [0x50]);

        var profile = Path.Combine(directory, "profile");
        var album = new AlbumState { Folder = folder, Seconds = 2, IsOpen = false };
        var other = new AlbumState
        {
            Folder = Directory.CreateDirectory(Path.Combine(directory, "other")).FullName,
            Play = false,
            IsOpen = false,
            Anchor = new ScreenAnchor(300, 450)
        };
        var removable = new AlbumState { Folder = folder, Play = false, IsOpen = false, SizeMode = AlbumSizeMode.Square };
        removable.SaveView("01.webp", new ViewState(2, .4, .6));
        var store = new LibraryStore(profile);
        store.Save(new LibraryState { Albums = [album, other, removable], LastAlbum = album.Id });

        var finished = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            Exception? failure = null;
            try
            {
                var app = new App(profile);
                app.InitializeComponent();
                WidgetWindow[] exiting = [];
                var exitDeadline = new DispatcherTimer { Interval = TimeSpan.FromSeconds(4) };
                exitDeadline.Tick += (_, _) =>
                {
                    exitDeadline.Stop();
                    failure ??= new TimeoutException("退出应用没有关闭所有挂件。");
                    app.ExitKeepingAlbums();
                };
                app.Dispatcher.InvokeAsync(async () =>
                {
                    try
                    {
                        Assert.Empty(app.Windows.OfType<WidgetWindow>());
                        app.ShowWidget();
                        var restoring = Assert.Single(app.Windows.OfType<WidgetWindow>(), window => window.Title.EndsWith(" · photos", StringComparison.Ordinal));
                        Assert.False(restoring.ShowInTaskbar);
                        Assert.True(restoring.LoadingHint.IsVisible);
                        Assert.False(restoring.EmptyHint.IsVisible);
                        Assert.False(restoring.LoadingHint.IsHitTestVisible);
                        app.SetLanguage("en");
                        Assert.Equal("Loading data…", restoring.LoadingHint.Text);
                        app.SetLanguage(UiText.DefaultLanguage);
                        Assert.Equal("数据加载中…", restoring.LoadingHint.Text);
                        restoring.UpdateLayout();
                        Capture(restoring.WidgetRoot, "album-loading.png");

                        await ExercisePhotoToolbar(app, directory);
                        await CheckWidgetRemoval(app, store, removable.Id, album.Id, Path.Combine(folder, "01.webp"));
                        app.OpenAlbum(Assert.Single(app.SavedAlbums, entry => entry.Id == other.Id), activate: false);
                        app.NewAlbum(activate: false);
                        var draft = Assert.Single(app.Windows.OfType<WidgetWindow>(), window => window.Title.Contains("未设置相册"));
                        GetClosingMenuItems(draft);
                        await ExerciseWindows(app, store, album.Id);
                        var trayExit = await ExerciseTray(app, store);
                        exiting = app.Windows.OfType<WidgetWindow>().ToArray();
                        Assert.Equal(3, exiting.Length);
                        Assert.All(exiting, window => Assert.False(window.ShowInTaskbar));
                        var (_, exit) = GetClosingMenuItems(exiting[0]);
                        await AnswerExit(app, exiting[0], () => exit.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent)),
                            prompt => prompt.CancelButton);
                        Assert.False(app.IsExiting);
                        Assert.All(exiting, window => Assert.True(window.IsVisible));
                        exitDeadline.Start();
                        await AnswerExit(app, Assert.IsType<WidgetWindow>(app.PreferredWidget), trayExit.PerformClick,
                            prompt => prompt.ConfirmButton, capture: true);
                    }
                    catch (Exception error)
                    {
                        failure = error;
                        app.ExitKeepingAlbums();
                    }
                }, DispatcherPriority.Loaded);
                app.Run();
                exitDeadline.Stop();
                if (failure is null)
                {
                    Assert.True(app.IsExiting);
                    Assert.True(app.Tray?.Menu.IsDisposed);
                    Assert.Equal(3, exiting.Length);
                    Assert.All(exiting, window => Assert.False(window.IsVisible));
                    var saved = store.Load().Albums;
                    Assert.Equal(new[] { album.Id, other.Id }, saved.Select(item => item.Id));
                    Assert.All(saved, item => Assert.True(item.IsOpen));
                }
            }
            catch (Exception error) { failure = error; }
            if (failure is null)
                finished.TrySetResult();
            else
                finished.TrySetException(failure);
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();

        await finished.Task.WaitAsync(TimeSpan.FromSeconds(25));
        var parent = Path.TrimEndingDirectorySeparator(Path.GetTempPath());
        if (Path.GetDirectoryName(Path.GetFullPath(directory)) == parent &&
            (File.GetAttributes(directory) & FileAttributes.ReparsePoint) == 0)
            Directory.Delete(directory, recursive: true);
    }

    private static async Task ExercisePhotoToolbar(App app, string directory)
    {
        var folder = Directory.CreateDirectory(Path.Combine(directory, "toolbar")).FullName;
        var first = Path.Combine(folder, "02-first.png");
        var added = Path.Combine(folder, "01-added.png");
        var album = new AlbumState { Folder = folder, Play = false, Excluded = ["03-excluded.png"] };
        var viewer = new WidgetWindow(app, album) { ShowActivated = false };
        viewer.Show();
        try
        {
            await WaitUntil(() => viewer.EmptyHint.IsVisible);
            Hover(viewer, true);
            Assert.False(viewer.PhotoToolbar.IsHitTestVisible);
            using (var picture = new MagickImage(MagickColors.DarkSlateGray, 800, 600))
            using (var corner = new MagickImage(MagickColors.Coral, 40, 40))
            {
                picture.Composite(corner, 0, 0, CompositeOperator.Over);
                picture.Write(first, MagickFormat.Png);
            }
            var original = File.ReadAllBytes(first);
            Rescan(viewer);
            await WaitUntil(() => viewer.PhotoPosition.Text == "1 / 1");
            Assert.Equal("02-first.png", Picture(viewer));
            Hover(viewer, true);
            Assert.True(viewer.PhotoToolbar.IsHitTestVisible);
            Assert.False(viewer.PreviousButton.IsEnabled);
            Assert.False(viewer.NextButton.IsEnabled);
            Assert.True(viewer.RotateRightButton.IsEnabled);
            var originalBitmap = Assert.IsAssignableFrom<BitmapSource>(viewer.CanvasImage.Source);
            var marker = PixelAt(originalBitmap, 0, 0);
            var anchor = WindowPlacement.Anchor(Bounds(viewer), VisualTreeHelper.GetDpi(viewer).DpiScaleY);
            album.Anchor = anchor;

            Click(viewer.RotateLeftButton);
            var left = Assert.IsAssignableFrom<BitmapSource>(viewer.CanvasImage.Source);
            Assert.Equal((600, 800), (left.PixelWidth, left.PixelHeight));
            Assert.Equal(marker, PixelAt(left, 0, 799));
            Click(viewer.RotateRightButton);
            Assert.Same(originalBitmap, viewer.CanvasImage.Source);
            Click(viewer.RotateRightButton);
            var right = Assert.IsAssignableFrom<BitmapSource>(viewer.CanvasImage.Source);
            Assert.Equal((600, 800), (right.PixelWidth, right.PixelHeight));
            Assert.Equal(marker, PixelAt(right, 599, 0));
            Assert.Same(right, viewer.MapImage.Source);
            var (area, dpi) = WindowPlacement.WorkArea(anchor);
            var expected = WindowPlacement.Fit(new Size(600, 800), album.Layout, anchor, area, dpi);
            AssertAnchor(WindowPlacement.Anchor(expected, dpi), viewer);
            Assert.Equal(expected.Size, Bounds(viewer).Size);

            Hover(viewer, true);
            Wheel(viewer.ImageCanvas, 480);
            var zoomed = Frame(viewer.CanvasImage);
            var saved = album.GetView("02-first.png");
            Assert.True(saved.Zoom > 1);
            Assert.Equal(Visibility.Visible, viewer.Minimap.Visibility);
            viewer.UpdateLayout();
            Assert.True(BoundsInSurface(viewer.Minimap, viewer).Bottom <= BoundsInSurface(viewer.PhotoToolbar, viewer).Top);
            await WaitUntil(() => viewer.PhotoToolbar.Opacity == 1);
            Capture(viewer.WidgetRoot, "photo-toolbar-rotation.png");

            using (var newPhoto = new MagickImage(MagickColors.Teal, 640, 420))
                newPhoto.Write(added, MagickFormat.Png);
            File.Copy(added, Path.Combine(folder, "03-excluded.png"));
            File.WriteAllBytes(Path.Combine(folder, "04-broken.png"), [0x50]);
            Assert.Equal("1 / 1", viewer.PhotoPosition.Text);
            Rescan(viewer);
            await WaitUntil(() => viewer.PhotoPosition.Text == "2 / 2");
            Assert.Equal("02-first.png", Picture(viewer));
            Assert.Equal(zoomed, Frame(viewer.CanvasImage));
            Assert.Equal(saved, album.GetView("02-first.png"));
            Click(viewer.NextButton);
            await WaitUntil(() => Picture(viewer) == "01-added.png" && viewer.PhotoPosition.Text == "1 / 2");
            Assert.Equal(640, Assert.IsAssignableFrom<BitmapSource>(viewer.CanvasImage.Source).PixelWidth);
            Click(viewer.PreviousButton);
            await WaitUntil(() => Picture(viewer) == "02-first.png" && viewer.PhotoPosition.Text == "2 / 2");
            Assert.Equal(600, Assert.IsAssignableFrom<BitmapSource>(viewer.CanvasImage.Source).PixelWidth);
            Assert.Equal(original, File.ReadAllBytes(first));

            Hover(viewer, true);
            Click(viewer.InfoButton);
            Assert.Equal("02-first.png", viewer.PhotoInfoName.Text);
            Assert.StartsWith("800 × 600 px", viewer.PhotoInfoDetails.Text, StringComparison.Ordinal);
            Assert.EndsWith(" B", viewer.PhotoInfoDetails.Text, StringComparison.Ordinal);
            Assert.True(viewer.PhotoInfo.IsVisible);
            await WaitUntil(() => viewer.PhotoToolbar.Opacity == 1);
            viewer.UpdateLayout();
            Capture(viewer.WidgetRoot, "photo-toolbar-rescan-info.png");
            Hover(viewer, false);
            Assert.False(viewer.PhotoInfo.IsVisible);
            Assert.False(viewer.PhotoToolbar.IsHitTestVisible);
            Hover(viewer, true);
            Click(viewer.InfoButton);
            Click(viewer.InfoButton);
            Assert.False(viewer.PhotoInfo.IsVisible);
            Hover(viewer, false);
            Assert.False(viewer.PhotoToolbar.IsHitTestVisible);
            await WaitUntil(() => viewer.PhotoToolbar.Opacity == 0);

            await AnswerConfirmation(app, viewer, () => Click(viewer.RecycleButton), "移入回收站", dialog =>
            {
                Assert.Contains("02-first.png", dialog.Question.Text);
                return dialog.CancelButton;
            });
            Assert.Equal(original, File.ReadAllBytes(first));
            Assert.Equal("2 / 2", viewer.PhotoPosition.Text);

            album.Sizes[AlbumSizeMode.Square] = new(240, 240);
            SelectSquare(viewer);
            Hover(viewer, true);
            Assert.True(viewer.MorePhotoButton.IsVisible);
            Assert.False(viewer.PhotoFileButtons.IsVisible);
            Assert.True(viewer.RotateLeftButton.IsVisible);
            var square = Bounds(viewer);
            Click(viewer.RotateRightButton);
            Assert.Equal(square, Bounds(viewer));
            Assert.Equal(800, Assert.IsAssignableFrom<BitmapSource>(viewer.CanvasImage.Source).PixelWidth);
            var bar = BoundsInSurface(viewer.PhotoToolbar, viewer);
            Assert.InRange(bar.Left, 0, viewer.Surface.ActualWidth - bar.Width);
            Assert.False(bar.IntersectsWith(BoundsInSurface(viewer.ResizeGrip, viewer)));
            await WaitUntil(() => viewer.PhotoToolbar.Opacity == 1);
            Capture(viewer.WidgetRoot, "photo-toolbar-compact.png");
            Click(viewer.MorePhotoButton);
            var overflow = Assert.IsType<ContextMenu>(viewer.PhotoOverflowMenu);
            Assert.True(overflow.IsOpen);
            Assert.Equal(new[] { "照片信息", "在资源管理器中显示", "移入回收站" },
                overflow.Items.OfType<MenuItem>().Select(item => (string)item.Header));
            overflow.IsOpen = false;

            Click(viewer.RotateRightButton);
            Assert.Equal(600, Assert.IsAssignableFrom<BitmapSource>(viewer.CanvasImage.Source).PixelWidth);
            viewer.Close();
            viewer = new WidgetWindow(app, album) { ShowActivated = false };
            viewer.Show();
            await WaitUntil(() => viewer.PhotoPosition.Text == "2 / 2");
            Assert.Equal("02-first.png", Picture(viewer));
            Assert.Equal(800, Assert.IsAssignableFrom<BitmapSource>(viewer.CanvasImage.Source).PixelWidth);
            Assert.Equal(original, File.ReadAllBytes(first));

            if (Environment.GetEnvironmentVariable("PICTURE_WIDGET_TEST_RECYCLE") == "1")
            {
                Click(viewer.PreviousButton);
                await WaitUntil(() => viewer.PhotoPosition.Text == "1 / 2");
                Hover(viewer, true);
                Click(viewer.MorePhotoButton);
                var menu = Assert.IsType<ContextMenu>(viewer.PhotoOverflowMenu);
                Assert.True(menu.IsOpen);
                var recycle = Assert.Single(menu.Items.OfType<MenuItem>(), item => Equals(item.Header, "移入回收站"));
                await AnswerConfirmation(app, viewer, () => recycle.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent)), "移入回收站", dialog =>
                {
                    Assert.Contains("01-added.png", dialog.Question.Text);
                    return dialog.ConfirmButton;
                });
                await WaitUntil(() => viewer.PhotoPosition.Text == "1 / 1");
                Assert.Equal("02-first.png", Picture(viewer));
                Assert.False(File.Exists(added));
                Assert.Equal(original, File.ReadAllBytes(first));
                Hover(viewer, true);
                await WaitUntil(() => viewer.PhotoToolbar.Opacity == 1);
                viewer.UpdateLayout();
                Capture(viewer.WidgetRoot, "photo-toolbar-recycled.png");
            }
        }
        finally { if (viewer.IsVisible) viewer.Close(); }

        static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        static void Rescan(WidgetWindow window) => Assert.Single(ReadContextMenu(window).OfType<MenuItem>(),
            entry => Equals(entry.Header, "重新扫描")).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));

        static void SelectSquare(WidgetWindow window)
        {
            var modes = Assert.Single(ReadContextMenu(window).OfType<MenuItem>(), entry => Equals(entry.Header, "窗口尺寸"));
            Assert.Single(modes.Items.OfType<MenuItem>(), entry => Equals(entry.Header, "正方形 (1:1)"))
                .RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            window.UpdateLayout();
        }

        static Rect BoundsInSurface(FrameworkElement element, WidgetWindow window) =>
            new(element.TranslatePoint(new Point(), window.Surface), element.RenderSize);

        static byte[] PixelAt(BitmapSource source, int x, int y)
        {
            var bitmap = new FormatConvertedBitmap(source, PixelFormats.Bgra32, null, 0);
            var pixel = new byte[4];
            bitmap.CopyPixels(new Int32Rect(x, y, 1, 1), pixel, 4, 0);
            return pixel;
        }
    }

    private static async Task CheckWidgetRemoval(App app, LibraryStore store, Guid removedId, Guid keptId, string photo)
    {
        var existing = app.Windows.OfType<WidgetWindow>().ToArray();
        app.NewAlbum(activate: false);
        var blank = Assert.Single(app.Windows.OfType<WidgetWindow>().Except(existing));
        Assert.Single(ReadContextMenu(blank).OfType<MenuItem>(), item => Equals(item.Header, "移除此挂件"))
            .RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        Assert.False(blank.IsVisible);
        Assert.Equal(existing, app.Windows.OfType<WidgetWindow>());

        var album = Assert.Single(app.SavedAlbums, entry => entry.Id == removedId);
        app.OpenAlbum(album, activate: false);
        var widget = Assert.Single(app.Windows.OfType<WidgetWindow>().Except(existing));
        app.MarkActive(album);
        var photoBefore = File.ReadAllBytes(photo);
        void Remove() => Assert.Single(ReadContextMenu(widget).OfType<MenuItem>(), item => Equals(item.Header, "移除此挂件…"))
            .RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));

        await AnswerConfirmation(app, widget, Remove, "移除此挂件", dialog =>
        {
            Assert.Contains("photos", dialog.Question.Text);
            Assert.Contains("不会删除原始照片或文件夹", dialog.Question.Text);
            return dialog.CancelButton;
        });
        Assert.True(widget.IsVisible);
        Assert.Contains(store.Load().Albums, entry => entry.Id == removedId);

        await AnswerConfirmation(app, widget, Remove, "移除此挂件", dialog => dialog.ConfirmButton, "remove-widget-dialog.png");
        Assert.False(widget.IsVisible);
        Assert.Equal(existing, app.Windows.OfType<WidgetWindow>());
        Assert.DoesNotContain(app.SavedAlbums, entry => entry.Id == removedId);
        var saved = store.Load();
        Assert.DoesNotContain(saved.Albums, entry => entry.Id == removedId);
        Assert.Contains(saved.Albums, entry => entry.Id == keptId);
        Assert.NotEqual(removedId, saved.LastAlbum);
        Assert.Equal(photoBefore, File.ReadAllBytes(photo));
        app.MarkActive(Assert.Single(app.SavedAlbums, entry => entry.Id == keptId));
    }

    private static async Task ExerciseWindows(App app, LibraryStore store, Guid albumId)
    {
        var widgets = app.Windows.OfType<WidgetWindow>().ToArray();
        Assert.Equal(3, widgets.Length);
        var viewer = Assert.Single(widgets, window => window.Title.EndsWith(" · photos", StringComparison.Ordinal));
        var empty = Assert.Single(widgets, window => window.Title.EndsWith(" · other", StringComparison.Ordinal));
        var placeholder = Assert.Single(widgets, window => window.Title.Contains("未设置相册"));
        Assert.Equal(WindowStyle.None, viewer.WindowStyle);
        Assert.Equal("默认色卡", Picture(placeholder));
        Assert.Equal("右键选择文件夹", placeholder.EmptyHint.Text);
        Assert.Equal(Visibility.Visible, placeholder.EmptyPrompt.Visibility);
        Assert.False(placeholder.EmptyPrompt.IsHitTestVisible);
        Assert.False(placeholder.LoadingHint.IsVisible);
        Assert.False(viewer.Footer.IsHitTestVisible);

        Hover(viewer, true);
        await WaitUntil(() => Picture(viewer) == "01.webp");
        Assert.Equal(Visibility.Collapsed, viewer.EmptyPrompt.Visibility);
        Assert.False(viewer.LoadingHint.IsVisible);
        await WaitUntil(() => empty.EmptyHint.IsVisible);
        Assert.False(empty.LoadingHint.IsVisible);
        foreach (var (language, _) in UiText.Languages)
        {
            app.SetLanguage(language);
            await WaitUntil(() => placeholder.EmptyHint.Text == UiText.Get(language, "EmptyPrompt"));
            Assert.StartsWith(UiText.Get(language, "AppTitle"), viewer.Title, StringComparison.Ordinal);
            Assert.StartsWith(UiText.Get(language, "AppTitle"), placeholder.Title, StringComparison.Ordinal);
            await placeholder.Dispatcher.InvokeAsync(placeholder.UpdateLayout, DispatcherPriority.Loaded);
            Capture(placeholder.WidgetRoot, $"empty-{language}.png");
        }
        await WaitUntil(() => store.Load().Language == "zh-Hant");
        app.SetLanguage(UiText.DefaultLanguage);
        Assert.Equal("右键选择文件夹", placeholder.EmptyHint.Text);
        Assert.Equal("01.webp", Picture(viewer));
        await CheckTopmostSettings(viewer, placeholder, store, albumId);
        Wheel(placeholder.ImageCanvas, 120);
        Assert.Equal(Visibility.Hidden, placeholder.EmptyPromptContent.Visibility);
        await WaitUntil(() => placeholder.EmptyPromptContent.Visibility == Visibility.Visible && placeholder.ZoomBadge.Opacity == 0);
        Assert.True(viewer.PhotoToolbar.IsHitTestVisible);
        Assert.Equal(Visibility.Visible, viewer.PausedNotice.Visibility);
        Assert.Equal("用户操作中，轮播暂停", ((TextBlock)viewer.PausedNotice.Child).Text);
        Assert.False(viewer.PausedNotice.IsHitTestVisible);
        Assert.True(viewer.ResizeGrip.IsHitTestVisible);
        var dockTop = viewer.FooterBridge.TranslatePoint(new Point(0, 0), viewer.WidgetRoot).Y;
        Assert.Equal(viewer.Surface.ActualHeight, dockTop, 5);
        var centerGap = new Point(viewer.WidgetRoot.ActualWidth / 2, dockTop + 2);
        Assert.Same(viewer.FooterBridge, viewer.WidgetRoot.InputHitTest(centerGap));
        Assert.Null(viewer.WidgetRoot.InputHitTest(new Point(2, dockTop + 2)));
        Assert.Equal(5d, viewer.GripLine.Height);
        var dockCenter = dockTop + viewer.FooterBridge.ActualHeight / 2;
        Assert.Equal(dockCenter, VerticalCenter(viewer.GripLine, viewer.WidgetRoot), 5);
        HoverGrip(viewer);
        Assert.Equal(Visibility.Visible, viewer.CloseDot.Visibility);
        var before = Bounds(viewer);
        Wheel(viewer.ImageCanvas, 360);
        Assert.EndsWith("%", viewer.ZoomText.Text);
        Assert.Equal(Visibility.Visible, viewer.Minimap.Visibility);
        Assert.Equal(before, Bounds(viewer));
        await Task.Delay(180);
        Assert.Equal(7d, viewer.GripLine.Height);
        viewer.UpdateLayout();
        Assert.Equal(dockCenter, VerticalCenter(viewer.GripLine, viewer.WidgetRoot), 5);
        var disc = Assert.IsAssignableFrom<FrameworkElement>(viewer.CloseDot.Template.FindName("Disc", viewer.CloseDot));
        Assert.Equal(dockCenter, VerticalCenter(disc, viewer.WidgetRoot), 5);
        await CheckMinimap(viewer);
        await WaitUntil(() => viewer.Minimap.Visibility == Visibility.Collapsed);

        Hover(viewer, true);
        HoverGrip(viewer);
        viewer.Surface.RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice, Environment.TickCount)
        { RoutedEvent = Mouse.MouseLeaveEvent });
        Assert.False(viewer.PhotoToolbar.IsHitTestVisible);
        Assert.False(viewer.ResizeGrip.IsHitTestVisible);
        Assert.True(viewer.FooterBridge.IsHitTestVisible);
        Assert.Equal(Visibility.Visible, viewer.CloseDot.Visibility);
        Wheel(viewer.Grip, 120);
        Assert.Equal(before, Bounds(viewer));

        Hover(viewer, true);
        var corner = before.BottomRight;
        Assert.True(viewer.BeginResize(corner));
        viewer.ResizeTo(corner + new Vector(46, 30));
        viewer.EndResize();
        var enlarged = Bounds(viewer);
        Assert.True(enlarged.Width > before.Width);
        Assert.True(enlarged.Height > before.Height);
        Assert.Equal(before.TopLeft, enlarged.TopLeft);

        var pointer = enlarged.TopLeft + new Vector(120, 100);
        var distance = new Vector(35, 32);
        viewer.BeginMiddleMove(pointer);
        viewer.MoveWithMiddleButton(pointer + distance);
        viewer.EndMiddleMove();
        var moved = Bounds(viewer);
        Assert.Equal(enlarged.TopLeft + distance, moved.TopLeft);
        Assert.Equal(enlarged.Size, moved.Size);
        var anchor = WindowPlacement.Anchor(moved, VisualTreeHelper.GetDpi(viewer).DpiScaleY);
        AssertAnchor(anchor, viewer);

        await Task.Delay(2200);
        Assert.Equal("01.webp", Picture(viewer));
        Hover(viewer, false);
        Assert.False(viewer.Footer.IsHitTestVisible);
        Assert.False(viewer.FooterBridge.IsHitTestVisible);
        Assert.Equal(Visibility.Collapsed, viewer.PausedNotice.Visibility);
        Assert.Null(viewer.WidgetRoot.InputHitTest(new Point(viewer.WidgetRoot.ActualWidth / 2, viewer.Surface.ActualHeight + 2)));
        await Task.Delay(800);
        Assert.Equal("01.webp", Picture(viewer));
        await WaitUntil(() => Picture(viewer) == "02.png");
        var (workArea, dpi) = WindowPlacement.WorkArea(anchor);
        var fittedPortrait = WindowPlacement.Fit(new Size(480, 720), new(AlbumSizeMode.Picture, new(enlarged.Width / dpi, 320)),
            anchor, workArea, dpi);
        AssertAnchor(WindowPlacement.Anchor(fittedPortrait, dpi), viewer);
        Assert.Equal(enlarged.Width, Bounds(viewer).Width);
        Assert.Equal("默认色卡", Picture(placeholder));

        Hover(viewer, true);
        var source = PresentationSource.FromVisual(viewer);
        Assert.NotNull(source);
        viewer.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, source, Environment.TickCount, Key.Left)
        { RoutedEvent = Keyboard.PreviewKeyDownEvent });
        await WaitUntil(() => Picture(viewer) == "01.webp");
        AssertAnchor(anchor, viewer);
        Assert.True(CanvasWidth(viewer) > viewer.Surface.ActualWidth);
        await WaitUntil(() => store.Load().Albums.Single(item => item.Id == albumId).GetView("01.webp").Zoom > 1);
        await CheckWindowSizeModes(viewer, store, albumId, source);

        app.SetLanguage("en");
        var album = app.SavedAlbums.Single(item => item.Id == albumId);
        var settings = new AlbumSettingsWindow(app, album)
        { Owner = viewer, ShowActivated = false };
        var tableCheck = settings.Dispatcher.InvokeAsync(async () =>
        {
            try { await CheckFileTable(settings, album); }
            finally { if (settings.IsVisible) settings.Close(); }
        }, DispatcherPriority.ApplicationIdle);
        var saved = settings.ShowDialog();
        await tableCheck.Task.Unwrap();
        Assert.True(saved);
        Assert.Equal("01.webp", Assert.Single(album.Excluded));

        app.SetLanguage(UiText.DefaultLanguage);
        var about = Assert.Single(ReadContextMenu(viewer).OfType<MenuItem>(), item => Equals(item.Header, "关于…"));
        await CheckAbout(app, viewer, () => about.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent)));
        await CheckCornerRounding(viewer, empty);
        await WaitUntil(() => store.Load().Albums.Single(item => item.Id == albumId).CornerRadius == 22);
        HoverGrip(viewer);
        viewer.CloseDot.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.False(viewer.IsVisible);
        Assert.True(placeholder.IsVisible);
        var afterClose = store.Load().Albums;
        Assert.False(afterClose.Single(item => item.Id == albumId).IsOpen);
        Assert.True(afterClose.Single(item => item.Id != albumId).IsOpen);
        Assert.Equal("01.webp", Assert.Single(afterClose.Single(item => item.Id == albumId).Excluded));

        var savedAlbums = GetSavedAlbumMenuItems(placeholder);
        Assert.Equal(new[] { "photos（未显示）", "other（已显示）" }, savedAlbums.Select(item => item.Header));
        var folder = Assert.IsType<string>(album.Folder);
        File.Copy(Path.Combine(folder, "02.png"), Path.Combine(folder, "04.png"));
        savedAlbums[0].RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        var reopened = Assert.Single(app.Windows.OfType<WidgetWindow>(), window => window.Title.EndsWith(" · photos", StringComparison.Ordinal));
        reopened.UpdateLayout();
        Assert.Null(reopened.Surface.InputHitTest(new Point(4, 4)));
        Assert.Equal(new[] { "photos（当前）", "other（已显示）" }, GetSavedAlbumMenuItems(reopened).Select(item => item.Header));
        await WaitUntil(() => Picture(reopened) == "02.png");
        await ExcludeShownImage(reopened);
        await WaitUntil(() => Picture(reopened) == "04.png");
        await ExcludeShownImage(reopened);
        Assert.Equal("默认色卡", Picture(reopened));
        Assert.False(GetExcludeImageCommand(reopened).IsEnabled);
        Assert.True(File.Exists(Path.Combine(folder, "02.png")));
        Assert.True(File.Exists(Path.Combine(folder, "04.png")));

        var (close, _) = GetClosingMenuItems(reopened);
        close.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        Assert.False(reopened.IsVisible);
        Assert.True(placeholder.IsVisible);
        var closed = store.Load().Albums.Single(item => item.Id == albumId);
        Assert.False(closed.IsOpen);
        Assert.Null(closed.CurrentFile);
        Assert.Equal(new[] { "01.webp", "02.png", "04.png" }, closed.Excluded.Order(StringComparer.OrdinalIgnoreCase));
    }

    private static async Task ExcludeShownImage(WidgetWindow widget)
    {
        await WaitUntil(() => GetExcludeImageCommand(widget).IsEnabled);
        GetExcludeImageCommand(widget).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
    }

    private static MenuItem GetExcludeImageCommand(WidgetWindow widget) => Assert.Single(ReadContextMenu(widget).OfType<MenuItem>(),
        item => Equals(item.Header, "排除当前图片"));

    private static MenuItem[] GetSavedAlbumMenuItems(WidgetWindow widget)
    {
        var submenu = Assert.Single(ReadContextMenu(widget).OfType<MenuItem>(), item => Equals(item.Header, "打开已保存的相册"));
        return submenu.Items.Cast<MenuItem>().ToArray();
    }

    private static async Task<Forms.ToolStripMenuItem> ExerciseTray(App app, LibraryStore store)
    {
        var tray = Assert.IsType<TrayIcon>(app.Tray);
        foreach (var window in app.Windows.OfType<WidgetWindow>().ToArray())
            window.Close();
        Assert.Empty(app.Windows.OfType<WidgetWindow>());
        Assert.False(app.IsExiting);
        Assert.False(tray.Menu.IsDisposed);

        app.SetLanguage("en");
        tray.RefreshMenu();
        Assert.Equal("Show widget", tray.Menu.Items[0].Text);
        app.SetLanguage(UiText.DefaultLanguage);
        tray.RefreshMenu();
        var commands = tray.Menu.Items.OfType<Forms.ToolStripMenuItem>().ToDictionary(item => Assert.IsType<string>(item.Text));
        Assert.Equal(new[] { "显示挂件", "新建挂件", "打开已保存的相册", "相册设置", "随 Windows 登录启动", "关于…", "退出应用" }, commands.Keys);
        Assert.False(commands["相册设置"].Enabled);
        Assert.False(commands["随 Windows 登录启动"].Enabled);
        Assert.False(commands["随 Windows 登录启动"].Checked);
        var saved = commands["打开已保存的相册"].DropDownItems.OfType<Forms.ToolStripMenuItem>().ToArray();
        Assert.Equal(new[] { "photos（未显示）", "other（未显示）" }, saved.Select(item => item.Text));
        Assert.All(store.Load().Albums, album => Assert.False(album.IsOpen));

        await CheckAbout(app, null, commands["关于…"].PerformClick);
        await AnswerExit(app, null, commands["退出应用"].PerformClick, prompt => prompt.CancelButton);
        await WaitUntil(() => app.CanRunGlobalCommands);
        Assert.Empty(app.Windows.OfType<WidgetWindow>());

        var last = store.Load();
        var lastName = Assert.Single(last.Albums, album => album.Id == last.LastAlbum).DisplayName("");
        commands["显示挂件"].PerformClick();
        await WaitUntil(() => app.Windows.OfType<WidgetWindow>().Any());
        var shown = Assert.Single(app.Windows.OfType<WidgetWindow>());
        Assert.EndsWith(" · " + lastName, shown.Title, StringComparison.Ordinal);
        commands["显示挂件"].PerformClick();
        await app.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
        Assert.Same(shown, Assert.Single(app.Windows.OfType<WidgetWindow>()));

        Assert.Single(saved, item => item.Text?.StartsWith(lastName + "（", StringComparison.Ordinal) == false).PerformClick();
        commands["新建挂件"].PerformClick();
        await WaitUntil(() => app.Windows.OfType<WidgetWindow>().Count() == 3);

        var original = app.Windows.OfType<WidgetWindow>().ToArray();
        app.NewAlbum(activate: false);
        var extra = Assert.Single(app.Windows.OfType<WidgetWindow>(), window => !original.Contains(window));
        tray.RefreshMenu();
        var emptyName = app.Text("EmptyAlbum");
        Assert.Equal(new[] { $"{emptyName}（1）", $"{emptyName}（2）" },
            GetTrayItem(tray.Menu.Items, "相册设置").DropDownItems.OfType<Forms.ToolStripMenuItem>()
                .Where(item => item.Text?.StartsWith(emptyName, StringComparison.Ordinal) == true).Select(item => item.Text));
        extra.Close();
        tray.RefreshMenu();

        Assert.DoesNotContain(tray.Menu.Items.OfType<Forms.ToolStripMenuItem>(), item => item.Text == "始终置顶");
        var otherAlbum = Assert.Single(app.OpenAlbums, album => album.HasSource && album.DisplayName("") != lastName);
        app.MarkActive(otherAlbum);
        Assert.NotSame(shown, app.PreferredWidget);
        var settings = GetTrayItem(tray.Menu.Items, "相册设置");
        Assert.True(settings.Enabled);
        GetTrayItem(settings.DropDownItems, lastName).PerformClick();
        await WaitUntil(() => app.Windows.OfType<AlbumSettingsWindow>().Any(window => window.IsVisible));
        var dialog = Assert.Single(app.Windows.OfType<AlbumSettingsWindow>());
        Assert.Same(shown, dialog.Owner);
        Assert.False(dialog.ShowInTaskbar);
        Assert.False(app.CanRunGlobalCommands);
        dialog.Close();
        await WaitUntil(() => app.CanRunGlobalCommands && app.Windows.OfType<WidgetWindow>().All(window => !window.LoadingHint.IsVisible));
        return GetTrayItem(tray.Menu.Items, "退出应用");
    }

    private static Forms.ToolStripMenuItem GetTrayItem(Forms.ToolStripItemCollection items, string text) =>
        Assert.Single(items.OfType<Forms.ToolStripMenuItem>(), item => item.Text == text);

    private static async Task CheckAbout(App app, WidgetWindow? owner, Action open)
    {
        const string title = "关于看图挂件";
        var opening = app.Dispatcher.InvokeAsync(open);
        await WaitUntil(() => app.Windows.OfType<Window>().Any(window => window.Title == title && window.IsVisible));
        var about = Assert.Single(app.Windows.OfType<Window>(), window => window.Title == title);
        try
        {
            Assert.Same(owner, about.Owner);
            Assert.False(about.ShowInTaskbar);
            Assert.False(app.CanRunGlobalCommands);
            Assert.Equal(typeof(App).Assembly.GetName().Version!.ToString(3),
                Assert.IsType<TextBlock>(about.FindName("AppVersion")).Text);
            Assert.Equal("Bian-Sh", Assert.IsType<TextBlock>(about.FindName("AppAuthor")).Text);
            var source = Assert.IsType<System.Windows.Documents.Hyperlink>(about.FindName("SourceLink"));
            Assert.Equal("https://github.com/Bian-Sh/PictureViewWidget", source.NavigateUri.AbsoluteUri);
            var close = Assert.IsType<Button>(about.FindName("CloseButton"));
            Assert.True(close.IsCancel);
            if (owner is null)
                Capture(about, "about-tray.png", about.Background);
            close.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.False(about.IsVisible);
        }
        finally { if (about.IsVisible) about.Close(); }
        await opening.Task;
        await WaitUntil(() => app.CanRunGlobalCommands);
    }

    private static (MenuItem Close, MenuItem Exit) GetClosingMenuItems(WidgetWindow widget)
    {
        var items = ReadContextMenu(widget);
        var close = Assert.IsType<MenuItem>(items[^2]);
        var exit = Assert.IsType<MenuItem>(items[^1]);
        Assert.Equal("关闭此挂件", close.Header);
        Assert.Equal("退出应用", exit.Header);
        return (close, exit);
    }

    private static ItemCollection ReadContextMenu(WidgetWindow widget)
    {
        var surface = widget.Surface;
        var constructor = typeof(ContextMenuEventArgs).GetConstructor(BindingFlags.Instance | BindingFlags.NonPublic,
            [typeof(object), typeof(bool), typeof(double), typeof(double)]);
        Assert.NotNull(constructor);
        surface.RaiseEvent((ContextMenuEventArgs)constructor.Invoke([surface, true, 40d, 40d]));
        surface.RaiseEvent((ContextMenuEventArgs)constructor.Invoke([surface, false, 40d, 40d]));
        return surface.ContextMenu.Items;
    }

    private static async Task CheckWindowSizeModes(WidgetWindow viewer, LibraryStore store, Guid albumId, PresentationSource source)
    {
        var originalSize = Bounds(viewer).Size;
        var originalView = store.Load().Albums.Single(album => album.Id == albumId).GetView("01.webp");
        MenuItem[] Choices() => Assert.Single(ReadContextMenu(viewer).OfType<MenuItem>(), item => Equals(item.Header, "窗口尺寸"))
            .Items.Cast<MenuItem>().ToArray();
        void Select(string name)
        {
            Assert.Single(Choices(), item => Equals(item.Header, name)).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            viewer.UpdateLayout();
            Assert.Equal(name, Assert.Single(Choices(), item => item.IsChecked).Header);
        }
        void Navigate(Key key) => viewer.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, source, Environment.TickCount, key)
        { RoutedEvent = Keyboard.PreviewKeyDownEvent });
        async Task EditCustom(Func<CustomSizeDialog, Task> exercise)
        {
            var item = Assert.Single(Choices(), item => Equals(item.Header, "自定义…"));
            var check = viewer.Dispatcher.InvokeAsync(async () =>
            {
                var dialog = Assert.Single(viewer.OwnedWindows.OfType<CustomSizeDialog>(), candidate => candidate.IsVisible);
                try { await exercise(dialog); }
                finally { if (dialog.IsVisible) dialog.Close(); }
            }, DispatcherPriority.ApplicationIdle);
            item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            await check.Task.Unwrap();
            viewer.UpdateLayout();
        }

        Assert.Equal(5, Choices().Length);
        Select("正方形 (1:1)");
        Assert.InRange(Math.Abs(viewer.Surface.ActualWidth - viewer.Surface.ActualHeight), 0, 1.5);
        Select("横屏 (16:9)");
        Assert.InRange(Math.Abs(viewer.Surface.ActualWidth - viewer.Surface.ActualHeight * 16 / 9), 0, 1.5);
        Select("竖屏 (9:16)");
        var portraitBounds = Bounds(viewer);
        var portraitSize = portraitBounds.Size;
        Assert.InRange(Math.Abs(viewer.Surface.ActualWidth - viewer.Surface.ActualHeight * 9 / 16), 0, 1.5);
        Assert.True(viewer.CanvasImage.Width > viewer.Surface.ActualWidth);

        var cornerPixel = new byte[4];
        Render(viewer.Surface).CopyPixels(new Int32Rect(4, 4, 1, 1), cornerPixel, 4, 0);
        Assert.True(cornerPixel[1] > cornerPixel[0] + 40 && cornerPixel[1] > cornerPixel[2] + 40);
        Capture(viewer.WidgetRoot, "window-mode-portrait-fill.png");
        Wheel(viewer.ImageCanvas, 120);
        var portraitZoomed = viewer.CanvasImage.Width;

        Navigate(Key.Right);
        await WaitUntil(() => Picture(viewer) == "02.png");
        Assert.Equal(portraitSize, Bounds(viewer).Size);
        Navigate(Key.Left);
        await WaitUntil(() => Picture(viewer) == "01.webp");
        Assert.Equal(portraitZoomed, viewer.CanvasImage.Width, 3);

        var portraitCanvas = viewer.Surface.RenderSize;
        viewer.BeginImageDrag(new Point(52, 64), select: false);
        await EditCustom(async dialog =>
        {
            Assert.InRange(Math.Abs(dialog.Value.Width - portraitCanvas.Width), 0, 1);
            Assert.InRange(Math.Abs(dialog.Value.Height - portraitCanvas.Height), 0, 1);
            Assert.True(dialog.SaveButton.IsEnabled);
            dialog.WidthInput.Text = "365";
            dialog.HeightInput.Text = "285";
            viewer.UpdateLayout();
            Assert.InRange(Math.Abs(viewer.Surface.ActualWidth - 365), 0, 1.5);
            Assert.InRange(Math.Abs(viewer.Surface.ActualHeight - 285), 0, 1.5);
            CheckSizeInputDragging(dialog, viewer);
            var preview = Bounds(viewer);

            dialog.WidthInput.Text = "";
            Assert.False(dialog.SaveButton.IsEnabled);
            Assert.NotEmpty(dialog.RangeError.Text);
            Assert.Equal(preview, Bounds(viewer));
            dialog.WidthInput.Text = "365";
            dialog.HeightInput.Text = "99999";
            Assert.False(dialog.SaveButton.IsEnabled);
            Assert.Equal(preview, Bounds(viewer));
            dialog.HeightInput.Text = "285";
            Assert.True(dialog.SaveButton.IsEnabled);
            Assert.Empty(dialog.RangeError.Text);
            Capture((FrameworkElement)dialog.Content, "custom-size-editor.png", dialog.Background);
            Capture(viewer.WidgetRoot, "custom-size-live-preview.png");

            await Task.Delay(400);
            var saved = store.Load().Albums.Single(album => album.Id == albumId);
            Assert.Equal(AlbumSizeMode.Portrait, saved.SizeMode);
            Assert.False(saved.Sizes.ContainsKey(AlbumSizeMode.Custom));
            dialog.CancelButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        });
        Assert.Equal(portraitBounds, Bounds(viewer));
        Assert.Equal(portraitZoomed, viewer.CanvasImage.Width, 3);
        Assert.Equal("竖屏 (9:16)", Assert.Single(Choices(), item => item.IsChecked).Header);

        await EditCustom(dialog =>
        {
            dialog.WidthInput.Text = "365";
            dialog.HeightInput.Text = "285";
            dialog.SaveButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            return Task.CompletedTask;
        });
        Assert.Equal("自定义…", Assert.Single(Choices(), item => item.IsChecked).Header);
        Assert.InRange(Math.Abs(viewer.Surface.ActualWidth - 365), 0, 1.5);
        Assert.InRange(Math.Abs(viewer.Surface.ActualHeight - 285), 0, 1.5);
        var custom = Bounds(viewer);
        Assert.True(viewer.BeginResize(custom.BottomRight));
        viewer.ResizeTo(custom.BottomRight + new Vector(0, -48));
        viewer.EndResize();
        var resized = Bounds(viewer).Size;
        Assert.Equal(custom.Width, resized.Width);
        Assert.True(resized.Height < custom.Height);
        Select("竖屏 (9:16)");
        Assert.Equal(portraitZoomed, viewer.CanvasImage.Width, 3);
        Assert.Equal(portraitSize, Bounds(viewer).Size);
        await EditCustom(dialog =>
        {
            Assert.Equal(resized, Bounds(viewer).Size);
            dialog.HeightInput.Text = "306";
            dialog.Close();
            return Task.CompletedTask;
        });
        Assert.Equal(portraitSize, Bounds(viewer).Size);
        Select("图片驱动");
        Assert.Equal(originalSize, Bounds(viewer).Size);
        await WaitUntil(() =>
        {
            var album = store.Load().Albums.Single(item => item.Id == albumId);
            var pictureSaved = album.GetView("01.webp");
            album.SizeMode = AlbumSizeMode.Custom;
            var customSaved = album.GetView("01.webp");
            var customDimensions = album.Layout.Dimensions;
            album.SizeMode = AlbumSizeMode.Portrait;
            var dpi = VisualTreeHelper.GetDpi(viewer).DpiScaleY;
            return pictureSaved == originalView && customSaved == ViewState.Fit && customDimensions.Width == resized.Width / dpi &&
                customDimensions.Height == resized.Height / dpi - WindowPlacement.DockHeight &&
                album.GetView("01.webp").Zoom > 1 && album.GetView("02.png") == ViewState.Fit;
        });
    }

    private static void CheckSizeInputDragging(CustomSizeDialog dialog, WidgetWindow viewer)
    {
        var width = dialog.WidthInput;
        var height = dialog.HeightInput;
        width.BeginScrub(100);
        width.ScrubTo(100);
        Assert.False(width.EndScrub());
        Assert.Equal(new AlbumDimensions(365, 285), dialog.Value);

        var step = Math.Max(24, (int)SystemParameters.MinimumHorizontalDragDistance + 1);
        width.BeginScrub(100);
        width.ScrubTo(100 + step);
        Assert.Equal(Math.Min(width.Maximum, 365 + step), dialog.Value.Width);
        viewer.UpdateLayout();
        Assert.InRange(Math.Abs(viewer.Surface.ActualWidth - dialog.Value.Width), 0, 1.5);
        width.ScrubTo(-10000);
        Assert.Equal(width.Minimum, dialog.Value.Width);
        Assert.True(dialog.SaveButton.IsEnabled);
        width.ScrubTo(-9990);
        Assert.Equal(Math.Min(width.Maximum, width.Minimum + 10), dialog.Value.Width);
        Assert.True(width.EndScrub());

        height.BeginScrub(100);
        height.ScrubTo(100 - step);
        Assert.Equal(Math.Max(height.Minimum, 285 - step), dialog.Value.Height);
        height.ScrubTo(10000);
        Assert.Equal(height.Maximum, dialog.Value.Height);
        height.ScrubTo(9990);
        Assert.Equal(Math.Max(height.Minimum, height.Maximum - 10), dialog.Value.Height);
        Assert.True(height.EndScrub());

        var negativeKey = new TextCompositionEventArgs(Keyboard.PrimaryDevice,
            new TextComposition(InputManager.Current, width, "-")) { RoutedEvent = TextCompositionManager.PreviewTextInputEvent };
        width.RaiseEvent(negativeKey);
        Assert.True(negativeKey.Handled);
        var negativePaste = new DataObjectPastingEventArgs(new DataObject(DataFormats.UnicodeText, "-20"), false, DataFormats.UnicodeText)
        { RoutedEvent = DataObject.PastingEvent };
        height.RaiseEvent(negativePaste);
        Assert.True(negativePaste.CommandCancelled);
        Assert.True(width.TryRead(out var readWidth) && readWidth > 0);
        Assert.True(height.TryRead(out var readHeight) && readHeight > 0);

        width.Text = "365";
        height.Text = "285";
        viewer.UpdateLayout();
    }

    private static async Task CheckCornerRounding(WidgetWindow widget, WidgetWindow other)
    {
        var corner = new Point(1, 1);
        var previewCorner = new Point(4, 4);
        var before = Bounds(widget);
        Assert.NotNull(widget.WidgetRoot.InputHitTest(corner));
        var presets = GetAppearanceItems(widget);
        Assert.True(presets.Single(item => Equals(item.Header, "直角")).IsChecked);
        presets.Single(item => Equals(item.Header, "大圆角")).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        widget.UpdateLayout();
        Assert.Null(widget.WidgetRoot.InputHitTest(previewCorner));
        GetAppearanceItems(widget).Single(item => Equals(item.Header, "直角")).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        widget.UpdateLayout();
        Assert.NotNull(widget.WidgetRoot.InputHitTest(corner));
        GetAppearanceItems(widget).Single(item => Equals(item.Header, "小圆角")).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        widget.UpdateLayout();
        Assert.Null(widget.WidgetRoot.InputHitTest(corner));
        Assert.NotNull(widget.WidgetRoot.InputHitTest(previewCorner));

        await AdjustCornerRadius(widget, start: 8, radius: 22, save: false);
        widget.UpdateLayout();
        Assert.NotNull(widget.WidgetRoot.InputHitTest(previewCorner));
        await AdjustCornerRadius(widget, start: 8, radius: 22, save: true);
        widget.UpdateLayout();
        Assert.Null(widget.WidgetRoot.InputHitTest(previewCorner));
        Assert.True(GetAppearanceItems(widget).Single(item => Equals(item.Header, "自定义圆角…")).IsChecked);
        Assert.NotNull(other.WidgetRoot.InputHitTest(corner));
        Assert.Equal(before, Bounds(widget));

        var bitmap = Render(widget.WidgetRoot);
        Assert.Equal(0, PixelAlpha(bitmap, 1, 1));
        Assert.Equal(255, PixelAlpha(bitmap, 40, 40));
        Capture(widget.WidgetRoot, "widget-rounded.png");

        Assert.True(widget.BeginResize(before.BottomRight));
        widget.ResizeTo(before.BottomRight + new Vector(-30, 0));
        widget.EndResize();
        widget.UpdateLayout();
        Assert.True(Bounds(widget).Width < before.Width);
        Assert.Null(widget.Surface.InputHitTest(new Point(widget.Surface.ActualWidth - 1, widget.Surface.ActualHeight - 1)));
    }

    private static MenuItem[] GetAppearanceItems(WidgetWindow widget) => Assert.Single(ReadContextMenu(widget).OfType<MenuItem>(),
        item => Equals(item.Header, "外观")).Items.OfType<MenuItem>().ToArray();

    private static async Task AdjustCornerRadius(WidgetWindow widget, double start, double radius, bool save)
    {
        var custom = GetAppearanceItems(widget).Single(item => Equals(item.Header, "自定义圆角…"));
        var check = widget.Dispatcher.InvokeAsync(() =>
        {
            var dialog = Assert.Single(widget.OwnedWindows.OfType<Window>(), window => window.IsVisible);
            try
            {
                var slider = Assert.IsType<Slider>(FindVisual<Slider>(dialog));
                Assert.Equal(start, slider.Value);
                Assert.Equal(255, PixelAlpha(Render(widget.WidgetRoot), 4, 4));
                slider.Value = radius;
                widget.UpdateLayout();
                Assert.Equal(0, PixelAlpha(Render(widget.WidgetRoot), 4, 4));
                Capture((FrameworkElement)dialog.Content, "widget-corner-radius.png", dialog.Background);
                var button = Assert.IsType<Button>(FindVisual<Button>(dialog, item => save ? item.IsDefault : item.IsCancel));
                button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            }
            finally
            {
                if (dialog.IsVisible)
                    dialog.Close();
            }
        }, DispatcherPriority.ApplicationIdle);
        custom.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        await check.Task;
    }

    private static async Task CheckTopmostSettings(WidgetWindow widget, WidgetWindow other, LibraryStore store, Guid albumId)
    {
        var handle = new WindowInteropHelper(widget).Handle;
        var menu = widget.CreateTopmostMenu();
        Assert.Equal("始终置顶", menu.Header);
        var items = menu.Items.Cast<MenuItem>().ToArray();
        Assert.Equal(2, items.Length);
        var enable = items[0];
        var fullscreen = items[1];
        Assert.False(enable.IsChecked);
        Assert.False(fullscreen.IsEnabled);
        Assert.False(widget.Topmost);
        Assert.False(IsNativeTopmost(handle));

        enable.IsChecked = true;
        enable.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        var wasActive = widget.IsActive;
        widget.ApplyTopmostPolicy(null);
        Assert.True(widget.Topmost);
        Assert.True(IsNativeTopmost(handle));
        Assert.True(fullscreen.IsEnabled);
        Assert.False(other.Topmost);

        WindowPlacement.SetZOrderWithoutActivating(handle, topmost: false);
        Assert.False(IsNativeTopmost(handle));
        Assert.True(widget.Topmost);
        widget.ApplyTopmostPolicy(null);
        Assert.True(IsNativeTopmost(handle));

        var coverage = new ForegroundCoverage(1, new Rect(-50000, -50000, 100000, 100000));
        widget.ApplyTopmostPolicy(coverage);
        Assert.False(widget.Topmost);
        Assert.False(IsNativeTopmost(handle));

        WindowPlacement.SetZOrderWithoutActivating(handle, topmost: true);
        Assert.True(IsNativeTopmost(handle));
        widget.ApplyTopmostPolicy(coverage);
        Assert.False(IsNativeTopmost(handle));

        fullscreen.IsChecked = true;
        fullscreen.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        widget.ApplyTopmostPolicy(coverage);
        Assert.True(widget.Topmost);
        Assert.True(IsNativeTopmost(handle));
        Assert.Equal(wasActive, widget.IsActive);
        Assert.False(other.Topmost);
        await WaitUntil(() => store.Load().Albums.Single(item => item.Id == albumId) is
            { AlwaysOnTop: true, AlwaysOnTopInFullscreen: true });

        fullscreen.IsChecked = false;
        fullscreen.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        widget.ApplyTopmostPolicy(coverage);
        Assert.False(widget.Topmost);
        widget.ApplyTopmostPolicy(null);
        Assert.True(widget.Topmost);
        Assert.True(IsNativeTopmost(handle));

        enable.IsChecked = false;
        enable.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        Assert.False(widget.Topmost);
        Assert.False(IsNativeTopmost(handle));
        Assert.False(fullscreen.IsEnabled);
    }

    private static bool IsNativeTopmost(nint window) => (GetWindowLong(window, -20) & 0x00000008) != 0;

    [DllImport("user32.dll", EntryPoint = "GetWindowLongW")]
    private static extern int GetWindowLong(nint window, int index);

    private static async Task CheckFileTable(AlbumSettingsWindow settings, AlbumState album)
    {
        var files = settings.Files;
        await WaitUntil(() => files.Items.Count == 3);
        Assert.Equal("Album settings", settings.Title);
        Assert.Equal("Files: 3", settings.FileCount.Text);
        Assert.Equal("Include subfolders", settings.Recursive.Content);
        Assert.Contains("Space", Assert.IsType<string>(settings.ExclusionShortcutHelp.ToolTip), StringComparison.Ordinal);
        Assert.Null(settings.FindName("Startup"));
        Assert.False(settings.RevealFile.IsEnabled);
        Assert.False(settings.DeleteFiles.IsEnabled);
        Assert.Equal(DataGridSelectionMode.Extended, files.SelectionMode);
        Assert.Equal(DataGridSelectionUnit.FullRow, files.SelectionUnit);
        Assert.Equal(DataGridHeadersVisibility.All, files.HeadersVisibility);
        Assert.Equal(new[] { "Thumbnail", "File name", "Crop", "Exclude" },
            files.Columns.Select(column => Assert.IsType<TextBlock>(column.Header).Text));

        await WaitUntil(() => files.ItemContainerGenerator.ContainerFromIndex(0) is FrameworkElement row &&
            row.DataContext?.GetType().GetProperty("Thumbnail")?.GetValue(row.DataContext) is BitmapSource);
        var rows = Enumerable.Range(0, 3).Select(index => Assert.IsType<DataGridRow>(files.ItemContainerGenerator.ContainerFromIndex(index))).ToArray();
        var items = rows.Select(row => row.Item).ToArray();
        var boxes = rows.Select(row => Assert.IsType<CheckBox>(FindVisual<CheckBox>(row))).ToArray();
        Assert.Equal(ClickMode.Press, Assert.IsType<DataGridRowHeader>(FindVisual<DataGridRowHeader>(rows[0])).ClickMode);
        Assert.Contains("%", (string)rows[0].Item.GetType().GetProperty("CropLabel")!.GetValue(rows[0].Item)!);
        await CheckThumbnailPeek(rows[0], rows[1]);

        FocusManager.SetFocusedElement(settings, settings.SelectAllFiles);
        settings.SelectAllFiles.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.Equal(3, files.SelectedItems.Count);
        PressSpaceInTable(settings);
        Assert.All(boxes, box => Assert.True(box.IsChecked));
        PressSpaceInTable(settings);
        Assert.All(boxes, box => Assert.False(box.IsChecked));

        FocusManager.SetFocusedElement(settings, settings.InvertSelection);
        settings.InvertSelection.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.Empty(files.SelectedItems);
        files.SelectedItems.Add(items[0]);
        FocusManager.SetFocusedElement(settings, settings.InvertSelection);
        settings.InvertSelection.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.Equal(2, files.SelectedItems.Count);
        Assert.Contains(items[1], files.SelectedItems.Cast<object>());
        Assert.Contains(items[2], files.SelectedItems.Cast<object>());
        PressSpaceInTable(settings);
        Assert.False(boxes[0].IsChecked);
        Assert.True(boxes[1].IsChecked);
        Assert.True(boxes[2].IsChecked);
        PressSpaceInTable(settings);
        Assert.All(boxes, box => Assert.False(box.IsChecked));
        files.UnselectAll();

        boxes[0].SetCurrentValue(ToggleButton.IsCheckedProperty, true);
        files.SelectedItems.Add(items[0]);
        files.SelectedItems.Add(items[2]);
        Assert.True(settings.DeleteFiles.IsEnabled);
        Assert.False(settings.RevealFile.IsEnabled);
        Assert.Equal("2 selected", settings.SelectionCount.Text);

        PressSpaceInTable(settings);
        Assert.False(boxes[0].IsChecked);
        Assert.False(boxes[1].IsChecked);
        Assert.True(boxes[2].IsChecked);

        PressSpaceInTable(settings);
        Assert.True(boxes[0].IsChecked);
        Assert.False(boxes[1].IsChecked);
        Assert.False(boxes[2].IsChecked);
        Assert.Equal(2, files.SelectedItems.Count);
        Assert.True(rows[0].IsSelected);
        Assert.False(rows[1].IsSelected);
        Assert.True(rows[2].IsSelected);
        Assert.Empty(album.Excluded);

        var click = new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Left)
        {
            RoutedEvent = UIElement.PreviewMouseLeftButtonDownEvent,
            Source = Assert.IsType<DataGridCell>(FindVisual<DataGridCell>(rows[0]))
        };
        files.RaiseEvent(click);
        Assert.True(click.Handled);
        Assert.Same(items[2], Assert.Single(files.SelectedItems.Cast<object>()));
        Assert.True(settings.RevealFile.IsEnabled);

        files.SelectedItems.Add(items[0]);
        var gutter = Assert.IsType<DataGridRowHeader>(FindVisual<DataGridRowHeader>(rows[0]));
        files.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Left)
        { RoutedEvent = UIElement.PreviewMouseLeftButtonDownEvent, Source = gutter });
        files.UnselectAll();
        files.SelectedItems.Add(items[0]);
        files.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Left)
        { RoutedEvent = UIElement.PreviewMouseLeftButtonUpEvent, Source = gutter });
        Assert.Same(items[2], Assert.Single(files.SelectedItems.Cast<object>()));

        await SortFiles(files, "Name", ListSortDirection.Ascending);
        Assert.Same(items[0], files.Items[0]);
        await SortFiles(files, "Name", ListSortDirection.Descending);
        Assert.Same(items[2], files.Items[0]);
        await SortFiles(files, "IsExcluded", ListSortDirection.Ascending);
        Assert.Same(items[0], files.Items[2]);
        await SortFiles(files, "IsExcluded", ListSortDirection.Descending);
        Assert.Same(items[0], files.Items[0]);
        if (!files.SelectedItems.Contains(items[0]))
            files.SelectedItems.Add(items[0]);

        await settings.Dispatcher.InvokeAsync(settings.UpdateLayout, DispatcherPriority.Loaded);
        Capture((FrameworkElement)settings.Content, "06-offline-settings.png", settings.Background);
        settings.SaveSettings.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    }

    private static void PressSpaceInTable(AlbumSettingsWindow settings)
    {
        var focused = Assert.IsAssignableFrom<UIElement>(FocusManager.GetFocusedElement(settings));
        Assert.True(ReferenceEquals(focused, settings.Files) || settings.Files.IsAncestorOf(focused));
        var source = PresentationSource.FromVisual(settings);
        Assert.NotNull(source);
        var key = new KeyEventArgs(Keyboard.PrimaryDevice, source, Environment.TickCount, Key.Space)
        { RoutedEvent = Keyboard.PreviewKeyDownEvent };
        focused.RaiseEvent(key);
        Assert.True(key.Handled);
    }

    private static async Task CheckThumbnailPeek(DataGridRow first, DataGridRow second)
    {
        var firstTarget = Assert.IsType<Border>(FindVisual<Border>(first, border => border.ToolTip is ToolTip));
        var secondTarget = Assert.IsType<Border>(FindVisual<Border>(second, border => border.ToolTip is ToolTip));
        await WaitUntil(() => ToolTipService.GetIsEnabled(firstTarget) && ToolTipService.GetIsEnabled(secondTarget));
        var firstPopup = Assert.IsType<ToolTip>(firstTarget.ToolTip);
        var secondPopup = Assert.IsType<ToolTip>(secondTarget.ToolTip);
        firstPopup.PlacementTarget = firstTarget;
        secondPopup.PlacementTarget = secondTarget;
        try
        {
            firstPopup.IsOpen = true;
            await WaitUntil(() => FindVisual<Image>(firstPopup)?.Source is BitmapSource { PixelWidth: 540, PixelHeight: 360 });
            Assert.NotNull(FindVisual<TextBlock>(firstPopup, text => text.Text == "01.webp"));
            Capture(firstPopup, "07-thumbnail-hover.png", firstPopup.Background);

            secondPopup.IsOpen = true;
            await WaitUntil(() => FindVisual<Image>(secondPopup)?.Source is BitmapSource { PixelWidth: 360, PixelHeight: 540 });
            Assert.NotNull(FindVisual<TextBlock>(secondPopup, text => text.Text == "02.png"));
            Assert.False(firstPopup.IsOpen);
            Assert.Null(firstPopup.Content);
        }
        finally
        {
            firstPopup.IsOpen = false;
            secondPopup.IsOpen = false;
        }
    }

    private static async Task SortFiles(DataGrid files, string property, ListSortDirection direction)
    {
        var header = Assert.IsType<DataGridColumnHeader>(FindVisual<DataGridColumnHeader>(files,
            item => item.Column?.SortMemberPath == property));
        var onClick = typeof(DataGridColumnHeader).GetMethod("OnClick", BindingFlags.Instance | BindingFlags.NonPublic);
        Assert.NotNull(onClick);
        onClick.Invoke(header, null);
        await WaitUntil(() => header.Column.SortDirection == direction &&
            files.Items.SortDescriptions.Any(sort => sort.PropertyName == property && sort.Direction == direction));
    }

    private static T? FindVisual<T>(DependencyObject parent, Func<T, bool>? match = null) where T : DependencyObject
    {
        for (var index = 0; index < VisualTreeHelper.GetChildrenCount(parent); index++)
        {
            var child = VisualTreeHelper.GetChild(parent, index);
            if (child is T item && (match is null || match(item)))
                return item;
            if (FindVisual(child, match) is { } result)
                return result;
        }
        return null;
    }

    private static async Task CheckMinimap(WidgetWindow window)
    {
        window.UpdateLayout();
        Assert.True(window.Minimap.IsHitTestVisible);
        Assert.InRange(window.MapCanvas.Width, 140, 144);
        var mapRight = window.Minimap.TranslatePoint(new Point(window.Minimap.ActualWidth, 0), window.Surface).X;
        var resizeLeft = window.ResizeGrip.TranslatePoint(new Point(), window.Surface).X;
        Assert.True(mapRight < resizeLeft);
        var initial = Frame(window.MapCurrent);
        var corner = new Point(window.MapCanvas.Width - 1, window.MapCanvas.Height - 1);
        window.TrackMap(corner, commit: false);
        var preview = Frame(window.MapPreview);
        Assert.NotEqual(initial.Location, preview.Location);
        Assert.Equal(initial, Frame(window.MapCurrent));
        Assert.Equal(initial.Size, preview.Size);
        Assert.Equal(window.MapCanvas.Width, preview.Right, 5);
        Assert.Equal(window.MapCanvas.Height, preview.Bottom, 5);
        window.UpdateLayout();
        Capture(window.WidgetRoot, "07-minimap-preview.png");

        window.TrackMap(corner, commit: true);
        Assert.Equal(preview.X, Frame(window.MapCurrent).X, 5);
        Assert.Equal(preview.Y, Frame(window.MapCurrent).Y, 5);
        window.TrackMap(new Point(1, 1), commit: true);
        Assert.Equal(0, Frame(window.MapCurrent).X, 5);
        Assert.Equal(0, Frame(window.MapCurrent).Y, 5);
        Assert.Equal(initial.Width, Frame(window.MapCurrent).Width, 5);
        Assert.Equal(initial.Height, Frame(window.MapCurrent).Height, 5);

        var imageLeft = Canvas.GetLeft(window.CanvasImage);
        window.BeginImageDrag(new Point(1, 80), select: false);
        window.MoveImageDrag(new Point(-20, 80));
        Assert.Equal(imageLeft - 21, Canvas.GetLeft(window.CanvasImage), 5);
        window.MoveImageDrag(new Point(-10, 80));
        Assert.Equal(imageLeft - 11, Canvas.GetLeft(window.CanvasImage), 5);
        window.MoveImageDrag(new Point(-10000, 80));
        Assert.Equal(window.MapCanvas.Width, Frame(window.MapCurrent).Right, 5);
        Hover(window, false);
        await Task.Delay(1350);
        Assert.Equal(Visibility.Visible, window.Minimap.Visibility);
        window.EndDragAt(new Point(-10, 80));
        Assert.Equal(Visibility.Collapsed, window.Minimap.Visibility);

        Hover(window, true);
        HoverGrip(window);
        Assert.Equal(Visibility.Visible, window.Minimap.Visibility);
    }

    private static Rect Frame(FrameworkElement rectangle) => new(Canvas.GetLeft(rectangle), Canvas.GetTop(rectangle),
        rectangle.Width, rectangle.Height);

    private static double CanvasWidth(WidgetWindow view) => view.CanvasImage.Width;
    private static string Picture(WidgetWindow view) => AutomationProperties.GetName(view.CanvasImage);
    private static Rect Bounds(Window view) => WindowPlacement.Bounds(new WindowInteropHelper(view).Handle);
    private static double VerticalCenter(FrameworkElement element, UIElement relativeTo) =>
        element.TranslatePoint(new Point(0, element.ActualHeight / 2), relativeTo).Y;

    private static void AssertAnchor(ScreenAnchor expected, WidgetWindow view)
    {
        var actual = WindowPlacement.Anchor(Bounds(view), VisualTreeHelper.GetDpi(view).DpiScaleY);
        Assert.InRange(Math.Abs(actual.X - expected.X), 0, 1);
        Assert.InRange(Math.Abs(actual.Y - expected.Y), 0, 1);
    }

    private static void Wheel(UIElement target, int delta) => target.RaiseEvent(new MouseWheelEventArgs(
        Mouse.PrimaryDevice, Environment.TickCount, delta) { RoutedEvent = Mouse.MouseWheelEvent });

    private static void Hover(WidgetWindow window, bool enter) => (enter ? window.Surface : window.WidgetRoot).RaiseEvent(new MouseEventArgs(
        Mouse.PrimaryDevice, Environment.TickCount) { RoutedEvent = enter ? Mouse.MouseEnterEvent : Mouse.MouseLeaveEvent });

    private static void HoverGrip(WidgetWindow window) => window.Grip.RaiseEvent(new MouseEventArgs(
        Mouse.PrimaryDevice, Environment.TickCount) { RoutedEvent = Mouse.MouseEnterEvent });

    private static async Task WaitUntil(Func<bool> ready)
    {
        var until = Environment.TickCount64 + 4600;
        while (!ready())
        {
            if (Environment.TickCount64 > until)
                throw new TimeoutException("窗口没有进入预期状态。");
            await Task.Delay(25);
        }
    }

    private static void Capture(FrameworkElement element, string name, Brush? background = null)
    {
        var directory = Environment.GetEnvironmentVariable("PICTURE_WIDGET_EVIDENCE_DIR");
        if (directory is null)
            return;
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(Render(element, background)));
        using var stream = File.Create(Path.Combine(directory, name));
        encoder.Save(stream);
    }

    private static BitmapSource Render(FrameworkElement element, Brush? background = null)
    {
        var visual = new DrawingVisual();
        var bounds = new Rect(new Size(element.ActualWidth, element.ActualHeight));
        using (var picture = visual.RenderOpen())
        {
            if (background is not null)
                picture.DrawRectangle(background, null, bounds);
            picture.DrawRectangle(new VisualBrush(element) { Stretch = Stretch.Fill }, null, bounds);
        }
        var bitmap = new RenderTargetBitmap((int)bounds.Width, (int)bounds.Height, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        return bitmap;
    }

    private static byte PixelAlpha(BitmapSource bitmap, int x, int y)
    {
        var pixel = new byte[4];
        bitmap.CopyPixels(new Int32Rect(x, y, 1, 1), pixel, 4, 0);
        return pixel[3];
    }

    private static Task AnswerExit(App app, WidgetWindow? view, Action request, Func<ConfirmationDialog, Button> choose, bool capture = false) =>
        AnswerConfirmation(app, view, request, "退出应用", choose, capture ? "08-exit-dialog.png" : null);

    private static async Task AnswerConfirmation(App app, WidgetWindow? view, Action request, string title,
        Func<ConfirmationDialog, Button> choose, string? capture = null)
    {
        var click = app.Dispatcher.InvokeAsync(request);
        await WaitUntil(() => app.Windows.OfType<ConfirmationDialog>().Any(window => window.IsVisible));
        var dialog = Assert.Single(app.Windows.OfType<ConfirmationDialog>());
        Assert.Same(view, dialog.Owner);
        Assert.Equal(title, dialog.Title);
        Assert.False(dialog.ShowInTaskbar);
        Assert.True(dialog.CancelButton.IsDefault);
        Assert.Same(dialog.CancelButton, FocusManager.GetFocusedElement(dialog));
        if (view is null)
            Assert.Equal(WindowStartupLocation.CenterScreen, dialog.WindowStartupLocation);
        else
        {
            var owner = Bounds(view);
            var prompt = Bounds(dialog);
            var center = new ScreenAnchor(owner.Left + owner.Width / 2, owner.Top + owner.Height / 2);
            var (work, _) = WindowPlacement.WorkArea(center);
            var left = Math.Clamp(center.X - prompt.Width / 2, work.Left, Math.Max(work.Left, work.Right - prompt.Width));
            var top = Math.Clamp(center.Y - prompt.Height / 2, work.Top, Math.Max(work.Top, work.Bottom - prompt.Height));
            Assert.True(Math.Abs(prompt.Left - left) <= 1 && Math.Abs(prompt.Top - top) <= 1,
                $"确认框未在工作区内相对挂件居中：挂件 {owner}，确认框 {prompt}，工作区 {work}。");
        }
        if (capture is not null)
            Capture((FrameworkElement)dialog.Content, capture, dialog.Background);
        choose(dialog).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await click.Task;
        Assert.False(dialog.IsVisible);
    }
}
