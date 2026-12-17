using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media.Imaging;

namespace PictureViewWidget;

public partial class AlbumSettingsWindow : Window
{
    private readonly App _app;
    private readonly AlbumState _album;
    private HashSet<string> _excluded;
    private CancellationTokenSource? _scan;
    private string? _directory;
    private bool _startupBefore, _ready, _closed;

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

        var count = Files.SelectedItems.Count;
        SelectionCount.Text = count == 0 ? "" : _app.Text("SelectedFileCount", count);
        ToggleExclusions.IsEnabled = count > 0;
    }

    private void OnFilesKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Space || Keyboard.Modifiers != ModifierKeys.None || Files.SelectedItems.Count == 0)
            return;

        if (!e.IsRepeat)
            InvertSelectedExclusions();
        e.Handled = true;
    }

    private void OnToggleExclusions(object sender, RoutedEventArgs e) => InvertSelectedExclusions();

    private void InvertSelectedExclusions()
    {
        foreach (var row in Files.SelectedItems.OfType<FilePreview>())
            row.IsExcluded = !row.IsExcluded;
    }

    private async Task RefreshFiles()
    {
        _scan?.Cancel();
        using var request = new CancellationTokenSource();
        _scan = request;
        var path = _directory;
        var recursive = Recursive.IsChecked == true;
        Files.ItemsSource = null;
        FileCount.Text = "";
        Status.Text = _app.Text(path is null ? "SelectFolderHint" : "Scanning");

        try
        {
            var files = await Task.Run(() => AlbumImages.Scan(path, recursive, request.Token), request.Token);
            request.Token.ThrowIfCancellationRequested();
            var rows = files.Select(file => new FilePreview(file, _excluded, _app)).ToList();
            Files.ItemsSource = rows;
            FileCount.Text = _app.Text("FileCount", rows.Count);
            Status.Text = path is null ? _app.Text("SelectFolderHint") : rows.Count == 0 ? _app.Text("NoImages") : "";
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

    private sealed class FilePreview(AlbumFile file, HashSet<string> excluded, App app) : INotifyPropertyChanged
    {
        private bool _unreadable = !file.Recognized;

        public string Name => file.Name;
        public string ExclusionName => app.Text("ExcludeFile", file.Name);
        public BitmapSource? Thumbnail { get; private set; }
        public string Status => _unreadable ? app.Text("CannotOpen") : "";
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
            Thumbnail = photo?.Bitmap;
            if (Thumbnail is null)
            {
                _unreadable = true;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Status)));
            }
            else
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Thumbnail)));
        }
    }
}
