using System.IO;

namespace PictureViewWidget;

internal sealed class LibraryState
{
    public List<AlbumState> Albums { get; set; } = [];
    public Guid? LastAlbum { get; set; }
    public string Language { get; set; } = UiText.DefaultLanguage;
}

internal enum AlbumSizeMode { Picture = 0, Square = 1, Landscape = 2, Portrait = 3, Custom = 4 }

internal readonly record struct AlbumDimensions(double Width, double Height)
{
    public const double MinWidth = 240;
    public const double MinHeight = 152;
    public const int MaxDimension = 7680;
    public static AlbumDimensions Default => new(480, 320);

    public AlbumDimensions Normalize() => new(
        double.IsFinite(Width) ? Math.Clamp(Width, MinWidth, MaxDimension) : Default.Width,
        double.IsFinite(Height) ? Math.Clamp(Height, MinHeight, MaxDimension) : Default.Height);
}

internal readonly record struct AlbumLayout(AlbumSizeMode Mode, AlbumDimensions Dimensions)
{
    public bool FillsCanvas => Mode != AlbumSizeMode.Picture;
    public double? LockedRatio => Mode switch
    {
        AlbumSizeMode.Square => 1,
        AlbumSizeMode.Landscape => 16d / 9,
        AlbumSizeMode.Portrait => 9d / 16,
        _ => null
    };
}

internal readonly record struct PhotoViewKey(AlbumSizeMode Mode, string File);

internal sealed class AlbumState
{
    internal const int MaxCornerRadius = 32;
    private readonly Dictionary<PhotoViewKey, ViewState> _views = [];
    private readonly HashSet<PhotoViewKey> _changedViews = [];

    public Guid Id { get; set; } = Guid.NewGuid();
    public string? Folder { get; set; }
    public bool Recursive { get; set; }
    public bool Play { get; set; } = true;
    public int Seconds { get; set; } = 5;
    public HashSet<string> Excluded { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public AlbumSizeMode SizeMode { get; set; }
    public Dictionary<AlbumSizeMode, AlbumDimensions> Sizes { get; set; } = [];
    public bool IsOpen { get; set; } = true;
    public bool AlwaysOnTop { get; set; }
    public bool AlwaysOnTopInFullscreen { get; set; }
    public int CornerRadius { get; set => field = Math.Clamp(value, 0, MaxCornerRadius); }
    public ScreenAnchor? Anchor { get; set; }
    public string? CurrentFile { get; set; }

    internal bool HasSource => !string.IsNullOrWhiteSpace(Folder);
    internal AlbumLayout Layout => new(SizeMode, Sizes.GetValueOrDefault(SizeMode, AlbumDimensions.Default));
    internal IReadOnlyDictionary<PhotoViewKey, ViewState> Views => _views;
    internal IReadOnlySet<PhotoViewKey> ChangedViews => _changedViews;
    internal bool ViewsCleared { get; private set; }

    public string DisplayName(string emptyName) => string.IsNullOrEmpty(Folder) ? emptyName :
        Path.GetFileName(Path.TrimEndingDirectorySeparator(Folder)) is { Length: > 0 } name ? name : Folder;

    public ViewState GetView(string? file, AlbumSizeMode? mode = null) =>
        file is not null && _views.TryGetValue(Key(mode ?? SizeMode, file), out var view) ? view : ViewState.Fit;

    public void SaveView(string? file, ViewState view)
    {
        if (file is null)
            return;
        var key = Key(SizeMode, file);
        if (_views.GetValueOrDefault(key, ViewState.Fit) == view)
            return;
        if (view == ViewState.Fit)
            _views.Remove(key);
        else
            _views[key] = view;
        _changedViews.Add(key);
    }

    internal void RestoreView(AlbumSizeMode mode, string file, ViewState view)
    {
        if (view != ViewState.Fit)
            _views[Key(mode, file)] = view;
    }

    internal void AcceptViewChanges()
    {
        _changedViews.Clear();
        ViewsCleared = false;
    }

    internal void Normalize()
    {
        Excluded = new(Excluded ?? [], StringComparer.OrdinalIgnoreCase);
        Sizes = (Sizes ?? []).Where(size => Enum.IsDefined(size.Key))
            .ToDictionary(size => size.Key, size => size.Value.Normalize());
        if (!Enum.IsDefined(SizeMode))
            SizeMode = AlbumSizeMode.Picture;
        if (Anchor is { } anchor && (!double.IsFinite(anchor.X) || !double.IsFinite(anchor.Y)))
            Anchor = null;
        Seconds = Math.Clamp(Seconds, 1, 3600);
    }

    public void SetSource(string? folder, bool recursive, IEnumerable<string> excluded)
    {
        if (!string.Equals(Folder, folder, StringComparison.OrdinalIgnoreCase))
        {
            _views.Clear();
            _changedViews.Clear();
            ViewsCleared = true;
            CurrentFile = null;
        }
        Folder = folder;
        Recursive = recursive;
        Excluded = new HashSet<string>(excluded, StringComparer.OrdinalIgnoreCase);
    }

    private static PhotoViewKey Key(AlbumSizeMode mode, string file) => new(mode, file.ToUpperInvariant());
}

internal readonly record struct ScreenAnchor(double X, double Y);
