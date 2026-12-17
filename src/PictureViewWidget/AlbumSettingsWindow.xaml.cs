using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Imaging;
using Microsoft.Win32;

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
            Error.Text = "无法读取当前用户的启动项。";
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
        var picker = new OpenFolderDialog { Title = "选择图片文件夹", Multiselect = false };
        if (Directory.Exists(_directory))
            picker.InitialDirectory = _directory;
        if (picker.ShowDialog(this) != true)
            return;

        if (!string.Equals(_directory, picker.FolderName, StringComparison.OrdinalIgnoreCase))
            _excluded = new HashSet<string>(string.Equals(_album.Folder, picker.FolderName,
                StringComparison.OrdinalIgnoreCase) ? _album.Excluded : [], StringComparer.OrdinalIgnoreCase);
        _directory = picker.FolderName;
        FolderPath.Text = _directory;
        await RefreshFiles();
    }

    private async void OnRecursive(object sender, RoutedEventArgs e)
    {
        if (_ready)
            await RefreshFiles();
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
        Status.Text = path is null ? "请选择图片文件夹" : "正在扫描…";

        try
        {
            var files = await Task.Run(() => AlbumImages.Scan(path, recursive, request.Token), request.Token);
            request.Token.ThrowIfCancellationRequested();
            var rows = files.Select(file => new FilePreview(file, _excluded)).ToList();
            Files.ItemsSource = rows;
            FileCount.Text = $"{rows.Count} 个文件";
            Status.Text = path is null ? "请选择图片文件夹" : rows.Count == 0 ? "没有图片文件" : "";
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
            Error.Text = "轮播间隔须为 1 至 3600 秒。";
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
            Error.Text = "无法修改启动项：" + error.Message;
            return;
        }

        _album.SetSource(_directory, Recursive.IsChecked == true, _excluded);
        _album.Seconds = seconds;
        _album.Play = Play.IsChecked == true;
        DialogResult = true;
    }

    private sealed class FilePreview(AlbumFile file, HashSet<string> excluded) : INotifyPropertyChanged
    {
        public string Name => file.Name;
        public string ExclusionName => $"排除 {file.Name}";
        public BitmapSource? Thumbnail { get; private set; }
        public string Status { get; private set; } = file.Recognized ? "" : "无法打开";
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
                Status = "无法打开";
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Status)));
            }
            else
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Thumbnail)));
        }
    }
}
