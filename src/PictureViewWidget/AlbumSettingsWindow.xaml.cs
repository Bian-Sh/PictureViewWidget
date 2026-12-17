using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace PictureViewWidget;

public partial class AlbumSettingsWindow : Window
{
    private readonly App _app;
    private readonly AlbumState _album;
    private ObservableCollection<FilePreview> _rows = [];
    private HashSet<string> _excluded;
    private CancellationTokenSource? _scan;
    private CancellationTokenSource? _thumbnailPeekLoad;
    private ToolTip? _thumbnailPeek;
    private string? _directory;
    private bool _startupBefore, _ready, _closed;
    private (FilePreview Item, Point Origin, FilePreview[] Selection)? _rowClick;

    internal bool FilesRecycled { get; private set; }

    internal AlbumSettingsWindow(App app, AlbumState album)
    {
        _app = app;
        _album = album;
        _directory = album.Folder;
        _excluded = new(album.Excluded, StringComparer.OrdinalIgnoreCase);
        InitializeComponent();
        FolderPath.Text = _directory ?? "";
        Recursive.IsChecked = album.Recursive;
        Play.IsChecked = album.Play;
        Seconds.Text = album.Seconds.ToString(CultureInfo.InvariantCulture);
        Startup.IsEnabled = _app.CanChangeStartup;
        try { Startup.IsChecked = _startupBefore = _app.IsStartupEnabled(); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            Startup.IsEnabled = false;
            Error.Text = _app.Text("StartupReadFailed");
        }

        Loaded += async (_, _) =>
        {
            if (!_ready)
            {
                _ready = true;
                await RefreshFiles();
            }
        };
        Closed += (_, _) =>
        {
            _closed = true;
            _scan?.Cancel();
            CloseThumbnailPeek();
        };
    }

    private async void OnChooseFolder(object sender, RoutedEventArgs e)
    {
        var folder = _app.SelectFolder(this, _directory);
        if (folder is null)
            return;

        if (!string.Equals(_directory, folder, StringComparison.OrdinalIgnoreCase))
            _excluded = new HashSet<string>(string.Equals(_album.Folder, folder,
                StringComparison.OrdinalIgnoreCase) ? _album.Excluded : [], StringComparer.OrdinalIgnoreCase);
        _directory = folder;
        FolderPath.Text = _directory;
        await RefreshFiles();
    }

    private async void OnRecursive(object sender, RoutedEventArgs e)
    {
        if (_ready)
            await RefreshFiles();
    }

    private void OnFileSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!ReferenceEquals(e.OriginalSource, Files))
            return;

        UpdateFileActions();
    }

    private void UpdateFileActions()
    {
        var count = Files.SelectedItems.Count;
        SelectionCount.Text = count == 0 ? "" : _app.Text("SelectedFileCount", count);
        SelectAllFiles.IsEnabled = InvertSelection.IsEnabled = Files.Items.Count > 0;
        RevealFile.IsEnabled = count == 1;
        DeleteFiles.IsEnabled = count > 0;
    }

    private void OnSelectAllFiles(object sender, RoutedEventArgs e)
    {
        Files.SelectAll();
        ReturnFocusToFiles();
    }

    private void OnInvertSelection(object sender, RoutedEventArgs e)
    {
        var selected = Files.SelectedItems.OfType<FilePreview>().ToArray();
        if (selected.Length == Files.Items.Count)
            Files.UnselectAll();
        else
        {
            Files.SelectAll();
            foreach (var row in selected)
                Files.SelectedItems.Remove(row);
        }

        ReturnFocusToFiles();
    }

    private void ReturnFocusToFiles()
    {
        FocusManager.SetFocusedElement(this, Files);
        Files.Focus();
    }

    private void OnFilesMouseDown(object sender, MouseButtonEventArgs e)
    {
        _rowClick = null;
        if (Keyboard.Modifiers != ModifierKeys.None || e.OriginalSource is not DependencyObject hit ||
            FindAncestor<CheckBox>(hit) is not null ||
            ItemsControl.ContainerFromElement(Files, hit) is not DataGridRow { IsSelected: true, Item: FilePreview item })
            return;

        if (FindAncestor<DataGridRowHeader>(hit) is not null)
        {
            _rowClick = (item, e.GetPosition(Files), Files.SelectedItems.OfType<FilePreview>().ToArray());
            return;
        }

        Files.Focus();
        Files.SelectedItems.Remove(item);
        e.Handled = true;
    }

    private void OnFilesMouseMove(object sender, MouseEventArgs e)
    {
        if (_rowClick is { } click && Moved(e.GetPosition(Files), click.Origin))
            _rowClick = null;
    }

    private void OnFilesMouseUp(object sender, MouseButtonEventArgs e)
    {
        var pending = _rowClick;
        _rowClick = null;
        if (pending is not { } click || Keyboard.Modifiers != ModifierKeys.None)
            return;

        var point = e.GetPosition(Files);
        var hit = (e.OriginalSource is DataGridRowHeader ? e.OriginalSource : Files.InputHitTest(point)) as DependencyObject;
        if (Moved(point, click.Origin) || hit is null ||
            ItemsControl.ContainerFromElement(Files, hit) is not DataGridRow row || !ReferenceEquals(row.Item, click.Item))
            return;

        foreach (var item in click.Selection)
            if (!ReferenceEquals(item, click.Item) && !Files.SelectedItems.Contains(item))
                Files.SelectedItems.Add(item);
        Files.SelectedItems.Remove(click.Item);
    }

    private static bool Moved(Point current, Point origin) =>
        Math.Abs(current.X - origin.X) >= SystemParameters.MinimumHorizontalDragDistance ||
        Math.Abs(current.Y - origin.Y) >= SystemParameters.MinimumVerticalDragDistance;

    private static T? FindAncestor<T>(DependencyObject? item) where T : DependencyObject
    {
        while (item is not null)
        {
            if (item is T result)
                return result;
            item = item is Visual ? VisualTreeHelper.GetParent(item) : LogicalTreeHelper.GetParent(item);
        }
        return null;
    }

    private void OnFilesKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Space || Keyboard.Modifiers != ModifierKeys.None || Files.SelectedItems.Count == 0)
            return;

        if (!e.IsRepeat)
            InvertSelectedExclusions();
        e.Handled = true;
    }

    private void InvertSelectedExclusions()
    {
        foreach (var row in Files.SelectedItems.OfType<FilePreview>().ToArray())
            row.IsExcluded = !row.IsExcluded;
    }

    private void OnRevealFile(object sender, RoutedEventArgs e)
    {
        if (Files.SelectedItems.Count != 1 || Files.SelectedItems[0] is not FilePreview row)
            return;

        try { AlbumFileActions.Reveal(row.FullPath); }
        catch (Exception error) when (IsFileActionError(error))
        {
            MessageBox.Show(this, _app.Text("RevealFailed", row.Name), Title, MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void OnDeleteFiles(object sender, RoutedEventArgs e)
    {
        var selected = Files.SelectedItems.OfType<FilePreview>().ToArray();
        var directory = _directory;
        if (selected.Length == 0 || directory is null)
            return;

        CloseThumbnailPeek();
        var names = ListNames(selected.Select(row => row.Name).ToArray());
        if (MessageBox.Show(this, _app.Text("RecycleConfirm", selected.Length) + "\n\n" + names, _app.Text("DeleteFiles"),
                MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes)
            return;

        var owner = new WindowInteropHelper(this).Handle;
        var failures = new List<string>();
        foreach (var row in selected)
        {
            try
            {
                if (AlbumFileActions.Recycle(directory, row.FullPath, owner))
                {
                    FilesRecycled = true;
                    _rows.Remove(row);
                    continue;
                }
            }
            catch (Exception error) when (IsFileActionError(error)) { }
            failures.Add(row.Name);
        }

        FileCount.Text = _app.Text("FileCount", _rows.Count);
        Status.Text = _rows.Count == 0 ? _app.Text("NoImages") : "";
        UpdateFileActions();
        if (failures.Count != 0)
            MessageBox.Show(this, _app.Text("RecycleFailed") + "\n\n" + ListNames(failures), Title,
                MessageBoxButton.OK, MessageBoxImage.Warning);
    }

    private string ListNames(IReadOnlyList<string> names)
    {
        const int visible = 5;
        var list = string.Join("\n", names.Take(visible));
        return names.Count > visible ? list + "\n" + _app.Text("MoreFiles", names.Count - visible) : list;
    }

    private static bool IsFileActionError(Exception error) => error is IOException or UnauthorizedAccessException or COMException;

    private async Task RefreshFiles()
    {
        CloseThumbnailPeek();
        _scan?.Cancel();
        using var request = new CancellationTokenSource();
        _scan = request;
        var path = _directory;
        var recursive = Recursive.IsChecked == true;
        var sort = Files.Items.SortDescriptions.ToArray();
        Files.ItemsSource = null;
        _rows = [];
        FileCount.Text = "";
        Status.Text = _app.Text(path is null ? "SelectFolderHint" : "Scanning");
        UpdateFileActions();

        try
        {
            var files = await Task.Run(() => AlbumImages.Scan(path, recursive, request.Token), request.Token);
            request.Token.ThrowIfCancellationRequested();
            var screen = WindowPlacement.WorkArea(_album.Anchor);
            _rows = new(files.Select(file => new FilePreview(file, _excluded, _app, _album.GetView(file.Name), _album.Width, screen)));
            var view = CollectionViewSource.GetDefaultView(_rows);
            Files.ItemsSource = _rows;
            using (view.DeferRefresh())
            {
                foreach (var description in sort)
                    view.SortDescriptions.Add(description);
                if (view is ICollectionViewLiveShaping { CanChangeLiveSorting: true } live)
                {
                    live.LiveSortingProperties.Add(nameof(FilePreview.IsExcluded));
                    live.IsLiveSorting = true;
                }
            }
            foreach (var column in Files.Columns)
                column.SortDirection = sort.FirstOrDefault(description => description.PropertyName == column.SortMemberPath) is
                    { PropertyName: not null } description ? description.Direction : null;

            FileCount.Text = _app.Text("FileCount", _rows.Count);
            Status.Text = path is null ? _app.Text("SelectFolderHint") : _rows.Count == 0 ? _app.Text("NoImages") : "";
            UpdateFileActions();
        }
        catch (OperationCanceledException) { }
        finally
        {
            if (_scan == request)
                _scan = null;
        }
    }

    private void OnPreviewLoaded(object sender, RoutedEventArgs e) => LoadPreview((Image)sender);
    private void OnPreviewContext(object sender, DependencyPropertyChangedEventArgs e) => LoadPreview((Image)sender);

    private async void LoadPreview(Image image)
    {
        if (_closed || !image.IsLoaded || image.DataContext is not FilePreview { CanLoad: true } row)
            return;
        row.CanLoad = false;
        await row.Load();
    }

    private async void OnThumbnailPeekOpened(object sender, RoutedEventArgs e)
    {
        var popup = (ToolTip)sender;
        if (_closed || popup.PlacementTarget is not FrameworkElement { DataContext: FilePreview { Thumbnail: not null } row } target)
        {
            popup.IsOpen = false;
            return;
        }

        CloseThumbnailPeek();
        _thumbnailPeek = popup;
        using var request = new CancellationTokenSource();
        _thumbnailPeekLoad = request;
        popup.Content = new ThumbnailPeek(row.Name, null, _app.Text("LoadingPreview"));
        try
        {
            var photo = await Task.Run(() => AlbumImages.Read(row.FullPath, 540, request.Token), request.Token);
            if (!request.IsCancellationRequested && popup.IsOpen && ReferenceEquals(target.DataContext, row))
                popup.Content = new ThumbnailPeek(row.Name, photo?.Bitmap, photo is null ? _app.Text("CannotOpen") : "");
        }
        catch (OperationCanceledException) { }
        finally
        {
            if (ReferenceEquals(_thumbnailPeekLoad, request))
                _thumbnailPeekLoad = null;
        }
    }

    private void OnThumbnailTargetChanged(object sender, DependencyPropertyChangedEventArgs e) => ClosePeekForTarget(sender);
    private void OnThumbnailTargetUnloaded(object sender, RoutedEventArgs e) => ClosePeekForTarget(sender);

    private void ClosePeekForTarget(object target)
    {
        if (ReferenceEquals(_thumbnailPeek?.PlacementTarget, target))
            CloseThumbnailPeek();
    }

    private void OnThumbnailPeekClosed(object sender, RoutedEventArgs e)
    {
        if (ReferenceEquals(_thumbnailPeek, sender))
            CloseThumbnailPeek();
    }

    private void CloseThumbnailPeek()
    {
        _thumbnailPeekLoad?.Cancel();
        _thumbnailPeekLoad = null;
        if (_thumbnailPeek is not { } popup)
            return;

        _thumbnailPeek = null;
        popup.IsOpen = false;
        popup.Content = null;
    }

    private sealed record ThumbnailPeek(string Name, BitmapSource? Bitmap, string Status);

    private void OnSave(object sender, RoutedEventArgs e)
    {
        if (!int.TryParse(Seconds.Text, NumberStyles.None, CultureInfo.InvariantCulture, out var seconds) || seconds is < 1 or > 3600)
        {
            Error.Text = _app.Text("InvalidInterval");
            Seconds.SelectAll();
            Seconds.Focus();
            return;
        }

        try
        {
            var startup = Startup.IsChecked == true;
            if (Startup.IsEnabled && startup != _startupBefore)
                _app.SetStartup(startup);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            Error.Text = _app.Text("StartupWriteFailed", error.Message);
            return;
        }

        _album.SetSource(_directory, Recursive.IsChecked == true, _excluded);
        _album.Seconds = seconds;
        _album.Play = Play.IsChecked == true;
        DialogResult = true;
    }

    private sealed class FilePreview(AlbumFile file, HashSet<string> excluded, App app, ViewState view, double widgetWidth,
        (Rect Area, double Dpi) screen) : INotifyPropertyChanged
    {
        private bool _unreadable = !file.Recognized;

        public string Name => file.Name;
        public string FullPath => file.FullPath;
        public string ExclusionName => app.Text("ExcludeFile", file.Name);
        public BitmapSource? Thumbnail { get; private set; }
        public string Status => _unreadable ? app.Text("CannotOpen") : "";
        public string CropLabel { get; private set; } = "";
        public string? CropDetail { get; private set; }
        public bool CanLoad { get; set; } = file.Recognized;

        public bool IsExcluded
        {
            get => excluded.Contains(file.Name);
            set
            {
                if (value ? excluded.Add(file.Name) : excluded.Remove(file.Name))
                    PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsExcluded)));
            }
        }

        public event PropertyChangedEventHandler? PropertyChanged;

        public async Task Load()
        {
            var photo = await Task.Run(() => AlbumImages.Read(file.FullPath, 144, CancellationToken.None));
            if (photo is null)
            {
                _unreadable = true;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Status)));
                return;
            }

            Thumbnail = photo.Bitmap;
            var viewport = new Viewport();
            viewport.Open(photo.OriginalSize, view, WindowPlacement.FittedCanvasSize(photo.OriginalSize, widgetWidth, screen.Area, screen.Dpi));
            var crop = viewport.VisibleSource;
            var scale = UiText.ScalePercent(viewport.Scale * screen.Dpi);
            CropLabel = viewport.CanPan ? scale + " · " + view.Zoom.ToString("0.##", UiText.Culture(app.Language)) + "×" : scale;
            CropDetail = app.Text("CropDetail", scale, UiText.ScalePercent(viewport.FitScale * screen.Dpi), crop.X, crop.Y,
                crop.Width, crop.Height, viewport.CanvasSize.Width, viewport.CanvasSize.Height, view.CenterX, view.CenterY);
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Thumbnail)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(CropLabel)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(CropDetail)));
        }
    }
}
