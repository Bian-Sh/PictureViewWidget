using System.IO;
using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace PictureViewWidget;

internal sealed class LibraryStore(string directory)
{
    private const int SchemaVersion = 1;
    private string DatabasePath => Path.Combine(directory, "albums.db");
    private string LegacyPath => Path.Combine(directory, "albums.json");

    public LibraryState Load() => Load(out _);

    public LibraryState Load(out bool hasSavedState)
    {
        var state = File.Exists(DatabasePath) ? ReadDatabase() : null;
        if (state is null && (ReadLegacy(LegacyPath) ?? ReadLegacy(LegacyPath + ".bak")) is { } legacy)
        {
            Save(legacy);
            state = legacy;
        }

        hasSavedState = state is not null;
        return state ?? new LibraryState();
    }

    public void Save(LibraryState state)
    {
        Directory.CreateDirectory(directory);
        using var connection = Open(SqliteOpenMode.ReadWriteCreate);
        using var transaction = connection.BeginTransaction();
        if (ReadVersion(transaction) == 0)
        {
            Execute(transaction, """
                CREATE TABLE app_state (
                    id INTEGER PRIMARY KEY CHECK (id = 1),
                    language TEXT NOT NULL,
                    last_album TEXT
                );
                CREATE TABLE albums (
                    id TEXT PRIMARY KEY,
                    position INTEGER NOT NULL,
                    settings TEXT NOT NULL
                );
                CREATE TABLE photo_views (
                    album_id TEXT NOT NULL REFERENCES albums(id) ON DELETE CASCADE,
                    mode INTEGER NOT NULL,
                    path TEXT NOT NULL,
                    zoom REAL NOT NULL,
                    center_x REAL NOT NULL,
                    center_y REAL NOT NULL,
                    PRIMARY KEY (album_id, mode, path)
                ) WITHOUT ROWID;
                """);
            Execute(transaction, $"PRAGMA user_version = {SchemaVersion}");
        }

        var existing = new HashSet<string>(StringComparer.Ordinal);
        using (var list = Command(transaction, "SELECT id FROM albums"))
        using (var rows = list.ExecuteReader())
            while (rows.Read())
                existing.Add(rows.GetString(0));

        var albums = state.Albums.Where(album => album.HasSource).ToArray();
        for (var index = 0; index < albums.Length; index++)
        {
            var album = albums[index];
            var id = album.Id.ToString("D");
            var isNew = !existing.Remove(id);
            Execute(transaction, """
                INSERT INTO albums (id, position, settings) VALUES ($id, $position, $settings)
                ON CONFLICT (id) DO UPDATE SET position = excluded.position, settings = excluded.settings
                WHERE albums.position <> excluded.position OR albums.settings <> excluded.settings
                """, ("$id", id), ("$position", index), ("$settings", JsonSerializer.Serialize(album)));
            SaveViews(transaction, album, id, isNew);
        }

        foreach (var id in existing)
            Execute(transaction, "DELETE FROM albums WHERE id = $id", ("$id", id));

        var last = albums.Any(album => album.Id == state.LastAlbum) ? state.LastAlbum : null;
        Execute(transaction, """
            INSERT INTO app_state (id, language, last_album) VALUES (1, $language, $last)
            ON CONFLICT (id) DO UPDATE SET language = excluded.language, last_album = excluded.last_album
            WHERE app_state.language <> excluded.language OR app_state.last_album IS NOT excluded.last_album
            """, ("$language", state.Language), ("$last", last?.ToString("D")));
        transaction.Commit();

        foreach (var album in albums)
            album.AcceptViewChanges();
    }

    private static void SaveViews(SqliteTransaction transaction, AlbumState album, string id, bool isNew)
    {
        if (album.ViewsCleared)
            Execute(transaction, "DELETE FROM photo_views WHERE album_id = $id", ("$id", id));

        var keys = isNew || album.ViewsCleared ? album.Views.Keys : album.ChangedViews;
        foreach (var key in keys)
        {
            if (album.Views.TryGetValue(key, out var view))
                Execute(transaction, """
                    INSERT INTO photo_views (album_id, mode, path, zoom, center_x, center_y)
                    VALUES ($id, $mode, $path, $zoom, $x, $y)
                    ON CONFLICT (album_id, mode, path) DO UPDATE
                    SET zoom = excluded.zoom, center_x = excluded.center_x, center_y = excluded.center_y
                    WHERE photo_views.zoom <> excluded.zoom OR photo_views.center_x <> excluded.center_x
                        OR photo_views.center_y <> excluded.center_y
                    """, ("$id", id), ("$mode", (int)key.Mode), ("$path", key.File),
                    ("$zoom", view.Zoom), ("$x", view.CenterX), ("$y", view.CenterY));
            else
                Execute(transaction, "DELETE FROM photo_views WHERE album_id = $id AND mode = $mode AND path = $path",
                    ("$id", id), ("$mode", (int)key.Mode), ("$path", key.File));
        }
    }

    private LibraryState? ReadDatabase()
    {
        using var connection = Open(SqliteOpenMode.ReadOnly);
        using var transaction = connection.BeginTransaction(deferred: true);
        if (ReadVersion(transaction) == 0)
            return null;

        var state = new LibraryState();
        using (var app = Command(transaction, "SELECT language, last_album FROM app_state WHERE id = 1"))
        using (var rows = app.ExecuteReader())
        {
            if (!rows.Read())
                throw new InvalidDataException(DatabasePath);
            state.Language = rows.GetString(0);
            state.LastAlbum = !rows.IsDBNull(1) && Guid.TryParse(rows.GetString(1), out var last) ? last : null;
        }

        using (var albums = Command(transaction, "SELECT settings FROM albums ORDER BY position"))
        using (var rows = albums.ExecuteReader())
        {
            while (rows.Read())
            {
                var album = JsonSerializer.Deserialize<AlbumState>(rows.GetString(0)) ?? throw new InvalidDataException(DatabasePath);
                album.Normalize();
                state.Albums.Add(album);
            }
        }

        var byId = state.Albums.ToDictionary(album => album.Id.ToString("D"));
        using var views = Command(transaction, "SELECT album_id, mode, path, zoom, center_x, center_y FROM photo_views");
        using var entries = views.ExecuteReader();
        while (entries.Read())
        {
            var mode = (AlbumSizeMode)entries.GetInt32(1);
            if (Enum.IsDefined(mode) && byId.TryGetValue(entries.GetString(0), out var album))
                album.RestoreView(mode, entries.GetString(2), new ViewState(entries.GetDouble(3), entries.GetDouble(4), entries.GetDouble(5)));
        }
        return state;
    }

    private static LibraryState? ReadLegacy(string path)
    {
        try
        {
            using var stream = File.OpenRead(path);
            using var document = JsonDocument.Parse(stream);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("Albums", out var list) ||
                list.ValueKind != JsonValueKind.Array || root.Deserialize<LibraryState>() is not { } state)
                return null;

            var index = 0;
            foreach (var entry in list.EnumerateArray())
            {
                if (entry.ValueKind != JsonValueKind.Object)
                    return null;
                var album = state.Albums[index++];
                album.SizeMode = AlbumSizeMode.Picture;
                album.Normalize();
                var width = entry.TryGetProperty("Width", out var value) && value.ValueKind == JsonValueKind.Number &&
                    value.TryGetDouble(out var saved) ? saved : AlbumDimensions.Default.Width;
                album.Sizes[AlbumSizeMode.Picture] = (AlbumDimensions.Default with { Width = width }).Normalize();
                if (entry.TryGetProperty("Views", out var views))
                    foreach (var (file, view) in views.Deserialize<Dictionary<string, ViewState>>() ?? [])
                        album.RestoreView(AlbumSizeMode.Picture, file, view);
            }

            state.Albums.RemoveAll(album => !album.HasSource);
            if (!state.Albums.Any(album => album.Id == state.LastAlbum))
                state.LastAlbum = null;
            return state;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }

    private SqliteConnection Open(SqliteOpenMode mode)
    {
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = DatabasePath, Mode = mode, Pooling = false, ForeignKeys = true, DefaultTimeout = 2
        }.ToString());
        try
        {
            connection.Open();
            return connection;
        }
        catch
        {
            connection.Dispose();
            throw;
        }
    }

    private int ReadVersion(SqliteTransaction transaction)
    {
        using var command = Command(transaction, "PRAGMA user_version");
        var version = Convert.ToInt32(command.ExecuteScalar());
        return version is 0 or SchemaVersion ? version : throw new InvalidDataException($"{DatabasePath} (schema {version})");
    }

    private static SqliteCommand Command(SqliteTransaction transaction, string sql, params (string Name, object? Value)[] parameters)
    {
        var command = transaction.Connection!.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        foreach (var (name, value) in parameters)
            command.Parameters.AddWithValue(name, value ?? DBNull.Value);
        return command;
    }

    private static void Execute(SqliteTransaction transaction, string sql, params (string Name, object? Value)[] parameters)
    {
        using var command = Command(transaction, sql, parameters);
        command.ExecuteNonQuery();
    }
}
