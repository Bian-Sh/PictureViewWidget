using System.IO;
using System.Text.Json;
using ImageMagick;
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
        var first = new AlbumState { Folder = workspace.Path, Recursive = true, Width = 540, Seconds = 13,
            Anchor = new ScreenAnchor(-960, 325), CurrentFile = "A.webp", AlwaysOnTop = true, AlwaysOnTopInFullscreen = true };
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
        Assert.Equal(540, persisted.Albums[0].Width);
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

        store.Save(state);
        var written = JsonSerializer.Deserialize<LibraryState>(File.ReadAllText(path))!;
        Assert.Equal(2, state.Albums.Count);
        Assert.Equal(configured.Id, Assert.Single(written.Albums).Id);
        Assert.Null(written.LastAlbum);
        Assert.Equal("ja", written.Language);

        File.WriteAllText(path, JsonSerializer.Serialize(state));
        var restored = store.Load();
        Assert.Equal(configured.Id, Assert.Single(restored.Albums).Id);
        Assert.Null(restored.LastAlbum);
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

        using var saved = JsonDocument.Parse(File.ReadAllText(path));
        Assert.Equal(expected, saved.RootElement.GetProperty("Albums")[0].GetProperty("CornerRadius").GetInt32());
    }

    [Fact]
    public void StoreKeepsLastGoodConfigurationWhenPrimaryIsUnreadable()
    {
        using var workspace = new TempFolder();
        var store = new LibraryStore(workspace.Path);
        var original = new AlbumState { Folder = workspace.Path, Width = 488 };
        store.Save(new LibraryState { Albums = [original] });
        original.Width = 600;
        store.Save(new LibraryState { Albums = [original] });
        File.WriteAllText(Path.Combine(workspace.Path, "albums.json"), "{");

        Assert.Equal(488, Assert.Single(store.Load().Albums).Width);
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
