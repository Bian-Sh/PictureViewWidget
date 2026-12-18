using System.IO;
using System.Text.Json;

namespace PictureViewWidget;

internal sealed class LibraryState
{
    public List<AlbumState> Albums { get; set; } = [];
    public Guid? LastAlbum { get; set; }
    public string Language { get; set; } = UiText.DefaultLanguage;
}

internal sealed class AlbumState
{
    internal const int MaxCornerRadius = 32;

    public Guid Id { get; set; } = Guid.NewGuid();
    public string? Folder { get; set; }
    public bool Recursive { get; set; }
    public bool Play { get; set; } = true;
    public int Seconds { get; set; } = 5;
    public HashSet<string> Excluded { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, ViewState> Views { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public bool IsOpen { get; set; } = true;
    public bool AlwaysOnTop { get; set; }
    public bool AlwaysOnTopInFullscreen { get; set; }
    public int CornerRadius { get; set => field = Math.Clamp(value, 0, MaxCornerRadius); }
    public double Width { get; set; } = 480;
    public ScreenAnchor? Anchor { get; set; }
    public string? CurrentFile { get; set; }

    internal bool HasSource => !string.IsNullOrWhiteSpace(Folder);

    public string DisplayName(string emptyName) => string.IsNullOrEmpty(Folder) ? emptyName :
        Path.GetFileName(Path.TrimEndingDirectorySeparator(Folder)) is { Length: > 0 } name ? name : Folder;

    public ViewState GetView(string? file) => file is not null && Views.TryGetValue(file, out var view) ? view : ViewState.Fit;

    public void SaveView(string? file, ViewState view)
    {
        if (file is null)
            return;
        if (view == ViewState.Fit)
            Views.Remove(file);
        else
            Views[file] = view;
    }

    public void SetSource(string? folder, bool recursive, IEnumerable<string> excluded)
    {
        if (!string.Equals(Folder, folder, StringComparison.OrdinalIgnoreCase))
        {
            Views.Clear();
            CurrentFile = null;
        }
        Folder = folder;
        Recursive = recursive;
        Excluded = new HashSet<string>(excluded, StringComparer.OrdinalIgnoreCase);
    }
}

internal readonly record struct ScreenAnchor(double X, double Y);

internal sealed class LibraryStore(string directory)
{
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };
    private string FilePath => Path.Combine(directory, "albums.json");

    public LibraryState Load() => Load(out _);

    public LibraryState Load(out bool hasSavedState)
    {
        var state = Read(FilePath) ?? Read(FilePath + ".bak");
        hasSavedState = state is not null;
        return state is null ? new LibraryState() : ConfiguredOnly(state);
    }

    public void Save(LibraryState state)
    {
        Directory.CreateDirectory(directory);
        var temporary = FilePath + ".tmp";
        using (var file = File.Create(temporary))
        {
            JsonSerializer.Serialize(file, ConfiguredOnly(state), Json);
            file.Flush(flushToDisk: true);
        }
        if (File.Exists(FilePath) && Read(FilePath) is not null)
        {
            File.Copy(FilePath, FilePath + ".bak.tmp", overwrite: true);
            File.Move(FilePath + ".bak.tmp", FilePath + ".bak", overwrite: true);
        }
        File.Move(temporary, FilePath, overwrite: true);
    }

    private static LibraryState ConfiguredOnly(LibraryState state)
    {
        var albums = state.Albums.Where(album => album.HasSource).ToList();
        return new LibraryState
        {
            Albums = albums,
            LastAlbum = albums.Any(album => album.Id == state.LastAlbum) ? state.LastAlbum : null,
            Language = state.Language
        };
    }

    private static LibraryState? Read(string path)
    {
        try
        {
            using var stream = File.OpenRead(path);
            var library = JsonSerializer.Deserialize<LibraryState>(stream, Json);
            if (library?.Albums is null)
                return null;

            foreach (var album in library.Albums)
            {
                album.Excluded = new(album.Excluded ?? [], StringComparer.OrdinalIgnoreCase);
                var views = new Dictionary<string, ViewState>(StringComparer.OrdinalIgnoreCase);
                foreach (var (file, view) in album.Views ?? [])
                    views[file] = view;
                album.Views = views;
                album.Width = double.IsFinite(album.Width) ? Math.Clamp(album.Width, 240, 7680) : 480;
                album.Seconds = Math.Clamp(album.Seconds, 1, 3600);
            }
            return library;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }
}
