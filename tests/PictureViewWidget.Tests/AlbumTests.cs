using System.IO;
using System.Text.Json;
using ImageMagick;
using Microsoft.Data.Sqlite;
using Microsoft.Win32;

namespace PictureViewWidget.Tests;

public sealed class AlbumTests
{
    [Theory]
    [InlineData("jpeg", MagickFormat.Jpeg)]
    [InlineData("png", MagickFormat.Png)]
    [InlineData("bmp", MagickFormat.Bmp)]
    [InlineData("gif", MagickFormat.Gif)]
    [InlineData("tiff", MagickFormat.Tiff)]
    [InlineData("ico", MagickFormat.Ico)]
    [InlineData("webp", MagickFormat.WebP)]
    [InlineData("avif", MagickFormat.Avif)]
    [InlineData("qoi", MagickFormat.Qoi)]
    public void CatalogDecodesRealImageAndPreview(string extension, MagickFormat format)
    {
        using var workspace = new TempFolder();
        var path = Path.Combine(workspace.Path, "image." + extension);
        WriteImage(path, format);

        var entry = Assert.Single(AlbumImages.Scan(workspace.Path, false, CancellationToken.None));
        Assert.True(entry.Recognized);
        var photo = Assert.IsType<Photo>(AlbumImages.Read(path, 8192, CancellationToken.None));
        var thumb = Assert.IsType<Photo>(AlbumImages.Read(path, 32, CancellationToken.None));
        Assert.True(photo.Bitmap.IsFrozen);
        Assert.Equal(96, photo.Bitmap.PixelWidth);
        Assert.Equal(64, photo.Bitmap.PixelHeight);
        Assert.Equal(32, thumb.Bitmap.PixelWidth);
        Assert.Equal(photo.OriginalSize, thumb.OriginalSize);
    }

    [Fact]
    public void CatalogRecursesAndKeepsCorruptFilesForPreviewButNotNavigation()
    {
        using var workspace = new TempFolder();
        var nested = Directory.CreateDirectory(Path.Combine(workspace.Path, "nested")).FullName;
        WriteImage(Path.Combine(workspace.Path, "1.png"), MagickFormat.Png);
        WriteImage(Path.Combine(nested, "2.webp"), MagickFormat.WebP);
        File.WriteAllText(Path.Combine(workspace.Path, "broken.png"), "invalid");
        File.WriteAllText(Path.Combine(workspace.Path, "ignored.txt"), "text");

        Assert.Equal(2, AlbumImages.Scan(workspace.Path, false, CancellationToken.None).Count);
        var list = AlbumImages.Scan(workspace.Path, true, CancellationToken.None);
        Assert.Equal(3, list.Count);
        Assert.False(Assert.Single(list, file => file.Name == "broken.png").Recognized);
        Assert.Null(AlbumImages.Read(Path.Combine(workspace.Path, "broken.png"), 144, CancellationToken.None));
        var browsable = AlbumImages.Browsable(list, new HashSet<string>(["1.PNG"], StringComparer.OrdinalIgnoreCase));
        Assert.Equal(@"nested\2.webp", Assert.Single(browsable).Name);
        Assert.True(File.Exists(Path.Combine(workspace.Path, "1.png")));
    }

    [Fact]
    public void MultipleAlbumStatesRoundTripAndEachViewAndExclusionIsIndependent()
    {
        using var workspace = new TempFolder();
        var store = new LibraryStore(workspace.Path);
        var first = new AlbumState { Folder = workspace.Path, Recursive = true, Seconds = 13,
            Anchor = new ScreenAnchor(-960, 325), CurrentFile = "A.webp", AlwaysOnTop = true, AlwaysOnTopInFullscreen = true };
        first.Sizes[AlbumSizeMode.Picture] = new(540, 320);
        var second = new AlbumState { Folder = workspace.Path, Play = false, IsOpen = false };
        var view = new ViewState(3.2, .45, .61);
        first.SaveView("A.webp", view);
        second.Excluded.Add("A.webp");
        store.Save(new LibraryState { Albums = [first, second], LastAlbum = first.Id, Language = "ja" });

        var persisted = store.Load();
        Assert.Equal(first.Id, persisted.LastAlbum);
        Assert.Equal("ja", persisted.Language);
        Assert.Equal(view, persisted.Albums[0].GetView("a.WEBP"));
        Assert.Equal(new ScreenAnchor(-960, 325), persisted.Albums[0].Anchor);
        Assert.Equal(540, persisted.Albums[0].Layout.Dimensions.Width);
        Assert.Equal("A.webp", persisted.Albums[0].CurrentFile);
        Assert.Equal(13, persisted.Albums[0].Seconds);
        Assert.True(persisted.Albums[0].Recursive);
        Assert.True(persisted.Albums[0].IsOpen);
        Assert.True(persisted.Albums[0].AlwaysOnTop);
        Assert.True(persisted.Albums[0].AlwaysOnTopInFullscreen);
        Assert.False(persisted.Albums[1].IsOpen);
        Assert.False(persisted.Albums[1].AlwaysOnTop);
        Assert.False(persisted.Albums[1].AlwaysOnTopInFullscreen);
        Assert.False(persisted.Albums[1].Play);
        Assert.Empty(persisted.Albums[0].Excluded);
        Assert.Contains("a.WEBP", persisted.Albums[1].Excluded, StringComparer.OrdinalIgnoreCase);
        Assert.Equal(ViewState.Fit, persisted.Albums[1].GetView("A.webp"));
    }

    [Fact]
    public void StoreDistinguishesAnEmptySavedStateFromFirstRun()
    {
        using var workspace = new TempFolder();
        var store = new LibraryStore(workspace.Path);

        Assert.Empty(store.Load(out var hasSavedState).Albums);
        Assert.False(hasSavedState);

        store.Save(new LibraryState());

        Assert.Empty(store.Load(out hasSavedState).Albums);
        Assert.True(hasSavedState);
    }

    [Fact]
    public void StoreOmitsUnconfiguredWidgetsAndDoesNotRestoreLegacyDrafts()
    {
        using var workspace = new TempFolder();
        var store = new LibraryStore(workspace.Path);
        var configured = new AlbumState { Folder = Path.Combine(workspace.Path, "offline"), IsOpen = false };
        var draft = new AlbumState();
        var state = new LibraryState { Albums = [draft, configured], LastAlbum = draft.Id, Language = "ja" };
        var path = Path.Combine(workspace.Path, "albums.json");

        var legacy = JsonSerializer.Serialize(state);
        File.WriteAllText(path, legacy);
        var migrated = store.Load();
        Assert.Equal(configured.Id, Assert.Single(migrated.Albums).Id);
        Assert.Null(migrated.LastAlbum);

        store.Save(state);
        var written = store.Load();
        Assert.Equal(2, state.Albums.Count);
        Assert.Equal(configured.Id, Assert.Single(written.Albums).Id);
        Assert.Null(written.LastAlbum);
        Assert.Equal("ja", written.Language);
        Assert.Equal(legacy, File.ReadAllText(path));
    }

    [Theory]
    [InlineData("", 0)]
    [InlineData(",\"CornerRadius\":-5", 0)]
    [InlineData(",\"CornerRadius\":22", 22)]
    [InlineData(",\"CornerRadius\":64", 32)]
    public void StoreKeepsCornerRadiusWithinTheSupportedRange(string option, int expected)
    {
        using var workspace = new TempFolder();
        var path = Path.Combine(workspace.Path, "albums.json");
        File.WriteAllText(path, "{\"Albums\":[{\"Folder\":\"photos\"" + option + "}]}");
        var store = new LibraryStore(workspace.Path);
        store.Save(store.Load());

        Assert.Equal(expected, Assert.Single(store.Load().Albums).CornerRadius);
    }

    [Fact]
    public void StoreMigratesReadableBackupOnceWithoutOverwritingIt()
    {
        using var workspace = new TempFolder();
        var store = new LibraryStore(workspace.Path);
        var primary = Path.Combine(workspace.Path, "albums.json");
        var backup = primary + ".bak";
        var view = new ViewState(2, .4, .6);
        var old = JsonSerializer.Serialize(new
        {
            Albums = new[] { new { Folder = workspace.Path, Width = 488, Views = new Dictionary<string, ViewState> { ["photo.png"] = view } } }
        });
        File.WriteAllText(backup, old);
        File.WriteAllText(primary, "{");

        var state = store.Load();
        var album = Assert.Single(state.Albums);
        Assert.Equal(AlbumSizeMode.Picture, album.SizeMode);
        Assert.Equal(488, album.Layout.Dimensions.Width);
        Assert.Equal(view, album.GetView("PHOTO.PNG"));
        Assert.Equal("{", File.ReadAllText(primary));
        Assert.Equal(old, File.ReadAllText(backup));

        album.SizeMode = AlbumSizeMode.Custom;
        album.Sizes[album.SizeMode] = new(600, 415);
        Assert.Equal(ViewState.Fit, album.GetView("photo.png"));
        store.Save(state);
        var reopened = Assert.Single(new LibraryStore(workspace.Path).Load().Albums);
        Assert.Equal(AlbumSizeMode.Custom, reopened.SizeMode);
        Assert.Equal(new AlbumDimensions(600, 415), reopened.Layout.Dimensions);
        reopened.SizeMode = AlbumSizeMode.Picture;
        Assert.Equal(view, reopened.GetView("photo.png"));
        Assert.Equal(488, reopened.Layout.Dimensions.Width);
    }

    [Fact]
    public void StoreWritesOnlyDirtyViewsAndResetDoesNotAffectOtherModes()
    {
        using var workspace = new TempFolder();
        var store = new LibraryStore(workspace.Path);
        var first = new AlbumState { Folder = workspace.Path, SizeMode = AlbumSizeMode.Portrait };
        var second = new AlbumState { Folder = workspace.Path, SizeMode = AlbumSizeMode.Portrait };
        var portrait = new ViewState(1, .29, .5);
        var landscape = new ViewState(1.8, .6, .5);
        first.SaveView("ä.png", portrait);
        first.SizeMode = AlbumSizeMode.Landscape;
        first.SaveView("ä.png", landscape);
        second.SaveView("ä.png", portrait);
        store.Save(new LibraryState { Albums = [first, second] });

        using var db = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = Path.Combine(workspace.Path, "albums.db"), Pooling = false
        }.ToString());
        db.Open();
        using var check = db.CreateCommand();
        check.CommandText = """
            CREATE TABLE view_edits (album_id TEXT, mode INTEGER, path TEXT);
            CREATE TRIGGER track_view_update AFTER UPDATE ON photo_views BEGIN
                INSERT INTO view_edits VALUES (new.album_id, new.mode, new.path);
            END;
            CREATE TRIGGER track_view_delete AFTER DELETE ON photo_views BEGIN
                INSERT INTO view_edits VALUES (old.album_id, old.mode, old.path);
            END;
            CREATE TRIGGER track_view_insert AFTER INSERT ON photo_views BEGIN
                INSERT INTO view_edits VALUES (new.album_id, new.mode, new.path);
            END;
            """;
        check.ExecuteNonQuery();

        var saved = store.Load();
        first = saved.Albums[0];
        Assert.Equal(landscape, first.GetView("Ä.PNG"));
        first.Sizes[first.SizeMode] = new(620, 320);
        first.SaveView("clean.png", ViewState.Fit);
        store.Save(saved);
        check.CommandText = "SELECT COUNT(*) FROM view_edits";
        Assert.Equal(0L, check.ExecuteScalar());
        first.SaveView("Ä.PNG", ViewState.Fit);
        store.Save(saved);
        Assert.Equal(1L, check.ExecuteScalar());

        var reopened = store.Load();
        Assert.Equal(ViewState.Fit, reopened.Albums[0].GetView("ä.png"));
        reopened.Albums[0].SizeMode = AlbumSizeMode.Portrait;
        Assert.Equal(portrait, reopened.Albums[0].GetView("ä.png"));
        Assert.Equal(portrait, reopened.Albums[1].GetView("ä.png"));

        reopened.Albums[0].SetSource(Path.Combine(workspace.Path, "different"), false, []);
        store.Save(reopened);
        var changed = store.Load();
        Assert.Equal(ViewState.Fit, changed.Albums[0].GetView("ä.png"));
        Assert.Equal(portrait, changed.Albums[1].GetView("ä.png"));
    }

    [Fact]
    public void StorePreservesAnUnreadableDatabaseEvenWhenLegacyJsonExists()
    {
        using var workspace = new TempFolder();
        var database = Path.Combine(workspace.Path, "albums.db");
        File.WriteAllText(database, "not a database");
        File.WriteAllText(Path.Combine(workspace.Path, "albums.json"), "{\"Albums\":[]}");

        Assert.Throws<SqliteException>(() => new LibraryStore(workspace.Path).Load());
        Assert.Equal("not a database", File.ReadAllText(database));
    }

    [Fact]
    public void StoreRemovingOneAlbumClearsItsViewsEvenWhenAnotherAlbumUsesTheSameFolder()
    {
        using var workspace = new TempFolder();
        var store = new LibraryStore(workspace.Path);
        var first = new AlbumState { Folder = workspace.Path };
        var second = new AlbumState { Folder = workspace.Path };
        var keptView = new ViewState(3, .6, .5);
        first.SaveView("photo.png", new ViewState(2, .4, .5));
        second.SaveView("photo.png", keptView);
        var state = new LibraryState { Albums = [first, second], LastAlbum = first.Id };
        store.Save(state);

        state.Albums.Remove(first);
        store.Save(state);
        var loaded = store.Load();
        var kept = Assert.Single(loaded.Albums);
        Assert.Equal(second.Id, kept.Id);
        Assert.Equal(keptView, kept.GetView("photo.png"));
        Assert.Null(loaded.LastAlbum);

        using var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = Path.Combine(workspace.Path, "albums.db"), Mode = SqliteOpenMode.ReadOnly, Pooling = false
        }.ToString());
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT album_id FROM photo_views";
        using var rows = command.ExecuteReader();
        Assert.True(rows.Read());
        Assert.Equal(second.Id.ToString("D"), rows.GetString(0));
        Assert.False(rows.Read());
    }

    [Fact]
    public void StartupRegistrationWritesAndRemovesOnlyItsOwnValue()
    {
        var path = @"Software\PictureViewWidget-Test-" + Guid.NewGuid().ToString("N");
        using var key = Registry.CurrentUser.CreateSubKey(path, writable: true, RegistryOptions.Volatile);
        try
        {
            key.SetValue("Unrelated", "keep");
            const string exe = @"C:\Some Folder\PictureViewWidget.exe";
            App.UpdateStartupValue(key, exe, true);
            Assert.Equal($"\"{exe}\"", key.GetValue("PictureViewWidget"));
            App.UpdateStartupValue(key, exe, false);
            Assert.Null(key.GetValue("PictureViewWidget"));
            Assert.Equal("keep", key.GetValue("Unrelated"));
        }
        finally
        {
            key.Dispose();
            Registry.CurrentUser.DeleteSubKey(path, throwOnMissingSubKey: false);
        }
    }

    private static void WriteImage(string path, MagickFormat format)
    {
        using var image = new MagickImage(MagickColors.DarkCyan, 96, 64);
        image.Write(path, format);
    }

    private sealed class TempFolder : IDisposable
    {
        public string Path { get; } = Directory.CreateTempSubdirectory("picture-view-widget-").FullName;

        public void Dispose()
        {
            var expectedParent = System.IO.Path.TrimEndingDirectorySeparator(System.IO.Path.GetTempPath());
            if (Directory.Exists(Path) && System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(Path)) == expectedParent &&
                (File.GetAttributes(Path) & FileAttributes.ReparsePoint) == 0)
                Directory.Delete(Path, recursive: true);
        }
    }
}
