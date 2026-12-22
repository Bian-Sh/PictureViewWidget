using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Threading;
using Microsoft.Data.Sqlite;
using Microsoft.Win32;

namespace PictureViewWidget;

public partial class App : Application
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string StartupName = "PictureViewWidget";
    private readonly Dictionary<Guid, WidgetWindow> _windows = [];
    private readonly DispatcherTimer _saveTimer = new() { Interval = TimeSpan.FromMilliseconds(350) };
    private readonly DispatcherTimer _topmostTimer = new() { Interval = TimeSpan.FromMilliseconds(250) };
    private LibraryStore? _store;
    private LibraryState _library = new();
    private ResourceDictionary? _localeResources;
    private Mutex? _instance;
    private bool _ownsInstance;
    private bool _dirty;
    private bool _exitPromptOpen;
    private bool _aboutOpen;
    private string? _lastSaveError;
    private readonly string? _profileOverride;

    public App() { }

    internal App(string profileDirectory) => _profileOverride = profileDirectory;

    internal Photo Placeholder { get; private set; } = null!;
    internal bool IsExiting { get; private set; }
    internal bool CanChangeStartup { get; private set; }
    internal TrayIcon? Tray { get; private set; }
    internal IEnumerable<AlbumState> SavedAlbums => _library.Albums.Where(album => album.HasSource);
    internal IEnumerable<AlbumState> OpenAlbums => _library.Albums.Where(album => _windows.ContainsKey(album.Id));
    internal string Language => _library.Language;
    internal bool CanRunGlobalCommands => !IsExiting && !_exitPromptOpen && !_aboutOpen && !_windows.Values.Any(window => window.IsDialogOpen);
    internal WidgetWindow? PreferredWidget =>
        _library.LastAlbum is { } id && _windows.TryGetValue(id, out var window) ? window : _windows.Values.FirstOrDefault();

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        var dataOption = Array.IndexOf(e.Args, "--data-dir");
        var overridePath = _profileOverride ?? (dataOption >= 0 && dataOption + 1 < e.Args.Length ? e.Args[dataOption + 1] : null);
        var directory = Path.TrimEndingDirectorySeparator(Path.GetFullPath(overridePath ??
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PictureViewWidget")));
        CanChangeStartup = overridePath is null;
        var identity = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(directory.ToUpperInvariant())));
        _instance = new Mutex(false, @"Local\PictureViewWidget-" + identity);
        try
        {
            _ownsInstance = _instance.WaitOne(0);
        }
        catch (AbandonedMutexException)
        {
            _ownsInstance = true;
        }
        if (!_ownsInstance)
        {
            Shutdown();
            return;
        }

        _store = new LibraryStore(directory);
        bool hasSavedState;
        try
        {
            _library = _store.Load(out hasSavedState);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or SqliteException or JsonException or InvalidDataException)
        {
            MessageBox.Show(Text("LoadFailed") + "\n" + error.Message, Text("AppTitle"), MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown(1);
            return;
        }
        _library.Language = UiText.Normalize(_library.Language);
        ApplyLanguageResources();
        Placeholder = AlbumImages.ColorCard();
        _saveTimer.Tick += (_, _) => SaveNow();
        _topmostTimer.Tick += (_, _) => UpdateTopmostWindows();
        Tray = new TrayIcon(this);
        if (!hasSavedState)
        {
            NewAlbum(activate: false);
            return;
        }
        foreach (var album in _library.Albums.Where(album => album.IsOpen).ToArray())
            OpenAlbum(album, activate: false);
    }

    internal string Text(string key, params object[] values) => UiText.Get(Language, key, values);

    internal string SavedAlbumLabel(AlbumState album, Guid? current = null)
    {
        var status = album.Id == current ? "AlbumCurrent" : album.IsOpen ? "AlbumShown" : "AlbumHidden";
        return Text("SavedAlbumEntry", album.DisplayName(Text("EmptyAlbum")), Text(status));
    }

    internal string? SelectFolder(Window owner, string? currentFolder)
    {
        var picker = new OpenFolderDialog { Title = Text("SelectFolder"), Multiselect = false };
        if (Directory.Exists(currentFolder))
            picker.InitialDirectory = currentFolder;
        return picker.ShowDialog(owner) == true ? picker.FolderName : null;
    }

    internal void SetLanguage(string language)
    {
        language = UiText.Normalize(language);
        if (Language == language)
            return;
        _library.Language = language;
        ApplyLanguageResources();
        Tray?.UpdateLanguage();
        foreach (var window in _windows.Values)
            window.UpdateLocalizedTitle();
        SaveSoon();
    }

    private void ApplyLanguageResources()
    {
        var dictionaries = Resources.MergedDictionaries;
        var localized = UiText.CreateResources(Language);
        if (_localeResources is null)
            dictionaries.Add(localized);
        else
            dictionaries[dictionaries.IndexOf(_localeResources)] = localized;
        _localeResources = localized;
    }

    internal void NewAlbum(bool activate = true)
    {
        var step = 32 * (_windows.Count % 6);
        var (work, dpi) = WindowPlacement.WorkArea(null);
        var album = new AlbumState
        {
            Anchor = new ScreenAnchor(work.Left + work.Width * .53 + step * dpi, work.Top + work.Height * .73 + step * dpi)
        };
        _library.Albums.Add(album);
        OpenAlbum(album, activate);
    }

    internal void ShowWidget()
    {
        if (PreferredWidget is { } window)
        {
            ActivateWidget(window);
            return;
        }

        var last = _library.Albums.FirstOrDefault(album => album.Id == _library.LastAlbum) ?? _library.Albums.LastOrDefault();
        if (last is not null)
            OpenAlbum(last);
        else
            NewAlbum();
    }

    internal void EditOpenAlbum(AlbumState album)
    {
        if (!_windows.TryGetValue(album.Id, out var window))
            return;
        ActivateWidget(window);
        window.EditAlbum();
    }

    private static void ActivateWidget(WidgetWindow window)
    {
        if (window.WindowState == WindowState.Minimized)
            window.WindowState = WindowState.Normal;
        window.Activate();
    }

    internal void OpenAlbum(AlbumState album, bool activate = true)
    {
        if (_windows.TryGetValue(album.Id, out var existing))
        {
            if (activate)
                ActivateWidget(existing);
            return;
        }

        var window = new WidgetWindow(this, album) { ShowActivated = activate };
        _windows.Add(album.Id, window);
        album.IsOpen = true;
        if (activate || _library.LastAlbum is null)
            MarkActive(album);
        window.Show();
        UpdateTopmostWindows();
        SaveSoon();
    }

    internal void MarkActive(AlbumState album)
    {
        if (!album.HasSource || _library.LastAlbum == album.Id)
            return;
        _library.LastAlbum = album.Id;
        SaveSoon();
    }

    internal void AlbumClosed(AlbumState album)
    {
        var wasRegistered = _library.Albums.Contains(album);
        _windows.Remove(album.Id);
        if (!IsExiting)
        {
            album.IsOpen = false;
            if (!album.HasSource)
                _library.Albums.Remove(album);
            UpdateTopmostWindows();
        }
        if (wasRegistered)
        {
            _dirty = true;
            SaveNow();
        }
    }

    internal void RemoveAlbum(AlbumState album)
    {
        if (IsExiting || !_windows.TryGetValue(album.Id, out var window))
            return;
        if (!album.HasSource)
        {
            window.Close();
            return;
        }

        var remaining = new LibraryState
        {
            Albums = _library.Albums.Where(item => item.Id != album.Id).ToList(),
            LastAlbum = _library.LastAlbum == album.Id ? null : _library.LastAlbum,
            Language = _library.Language
        };
        if (!TrySave(remaining, window))
            return;

        _library = remaining;
        window.Close();
    }

    internal void ExitKeepingAlbums()
    {
        IsExiting = true;
        SaveNow();
        Shutdown();
    }

    internal void ConfirmExit(WidgetWindow? owner = null)
    {
        if (!CanRunGlobalCommands)
            return;

        owner ??= PreferredWidget;
        _exitPromptOpen = true;
        try
        {
            if (owner is { WindowState: WindowState.Minimized })
                owner.WindowState = WindowState.Normal;
            var title = Text("ExitKeep");
            var question = Text("ExitQuestion");
            var confirmed = owner is null
                ? new ConfirmationDialog(null, title, question, title).ShowDialog() == true
                : owner.ShowConfirmation(title, question, title);
            if (confirmed && !IsExiting)
                ExitKeepingAlbums();
        }
        finally { _exitPromptOpen = false; }
    }

    internal void ShowAbout(WidgetWindow? owner = null)
    {
        if (!CanRunGlobalCommands)
            return;

        owner ??= PreferredWidget;
        _aboutOpen = true;
        try
        {
            if (owner is null || owner.WindowState == WindowState.Minimized)
                new AboutDialog(this, null).ShowDialog();
            else
                owner.ShowOwnedDialog(() => new AboutDialog(this, owner));
        }
        finally { _aboutOpen = false; }
    }

    protected override void OnSessionEnding(SessionEndingCancelEventArgs e)
    {
        IsExiting = true;
        SaveNow();
        base.OnSessionEnding(e);
    }

    protected override void OnExit(ExitEventArgs e)
    {
        Tray?.Dispose();
        _topmostTimer.Stop();
        SaveNow();
        if (_ownsInstance)
            _instance?.ReleaseMutex();
        _instance?.Dispose();
        base.OnExit(e);
    }

    internal void SaveSoon()
    {
        _dirty = true;
        _saveTimer.Stop();
        _saveTimer.Start();
    }

    internal void UpdateTopmostWindows()
    {
        if (IsExiting)
            return;

        var watchingFullscreen = _windows.Values.Any(window => window.WantsTopmost);
        if (_topmostTimer.IsEnabled != watchingFullscreen)
            _topmostTimer.IsEnabled = watchingFullscreen;

        var foreground = watchingFullscreen ? WindowPlacement.ReadForegroundCoverage() : null;
        foreach (var window in _windows.Values)
            window.ApplyTopmostPolicy(foreground);
    }

    private void SaveNow()
    {
        _saveTimer.Stop();
        if (_dirty)
            TrySave(_library);
    }

    private bool TrySave(LibraryState state, Window? owner = null)
    {
        try
        {
            _store?.Save(state);
            _dirty = false;
            _lastSaveError = null;
            return true;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or SqliteException or InvalidDataException)
        {
            if (_lastSaveError == error.Message)
                return false;
            _lastSaveError = error.Message;
            owner ??= _windows.Values.FirstOrDefault(window => window.IsVisible);
            if (owner is not null && !IsExiting)
                MessageBox.Show(owner, Text("SaveFailed") + "\n" + error.Message, Text("AppTitle"), MessageBoxButton.OK, MessageBoxImage.Warning);
            return false;
        }
    }

    internal bool IsStartupEnabled()
    {
        if (!CanChangeStartup)
            return false;
        using var key = Registry.CurrentUser.OpenSubKey(RunKey);
        return key?.GetValue(StartupName) is string { Length: > 0 };
    }

    internal void SetStartup(bool enabled)
    {
        if (!CanChangeStartup)
            return;
        if (enabled)
        {
            var exe = Environment.ProcessPath ?? throw new IOException(Text("NoExePath"));
            using var key = Registry.CurrentUser.CreateSubKey(RunKey);
            UpdateStartupValue(key, exe, true);
        }
        else
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKey, writable: true);
            if (key is not null)
                UpdateStartupValue(key, "", false);
        }
    }

    internal static void UpdateStartupValue(RegistryKey key, string exe, bool enabled)
    {
        if (enabled)
            key.SetValue(StartupName, $"\"{exe}\"", RegistryValueKind.String);
        else
            key.DeleteValue(StartupName, throwOnMissingValue: false);
    }
}
