using System.Text.Json;
using GameLauncher.Core.Launching;
using GameLauncher.Core.Models;
using GameLauncher.Core.Scanning;
using Microsoft.Data.Sqlite;

namespace GameLauncher.Core.Data;

public sealed class LibraryRepository
{
    private readonly string _path;
    private readonly object _gate = new();

    public LibraryRepository(string path) => _path = path;

    public void Initialize()
    {
        var directory = Path.GetDirectoryName(_path);
        if (!string.IsNullOrEmpty(directory))
            Directory.CreateDirectory(directory);

        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText =
                """
                CREATE TABLE IF NOT EXISTS games (
                    id TEXT PRIMARY KEY,
                    title TEXT NOT NULL,
                    platform INTEGER NOT NULL,
                    genre INTEGER NOT NULL,
                    install_path TEXT NOT NULL,
                    executable_path TEXT,
                    working_directory TEXT,
                    platform_app_id TEXT,
                    cover_path TEXT,
                    hero_path TEXT,
                    added_at TEXT NOT NULL,
                    last_played_at TEXT,
                    play_time_seconds INTEGER NOT NULL DEFAULT 0,
                    is_favorite INTEGER NOT NULL DEFAULT 0,
                    sort_order INTEGER NOT NULL DEFAULT 0,
                    folder TEXT,
                    summary TEXT,
                    is_hidden INTEGER NOT NULL DEFAULT 0,
                    logo_path TEXT,
                    play_status INTEGER NOT NULL DEFAULT 0,
                    progress_note TEXT,
                    tags TEXT,
                    save_path TEXT,
                    auto_backup_saves INTEGER NOT NULL DEFAULT 0,
                    metadata_locked INTEGER NOT NULL DEFAULT 0,
                    bgm_path TEXT,
                    screenshots_path TEXT,
                    disk_size_bytes INTEGER NOT NULL DEFAULT 0,
                    disk_size_updated_at TEXT,
                    developer TEXT,
                    release_year INTEGER,
                    igdb_id TEXT,
                    steamgrid_id TEXT
                );
                CREATE UNIQUE INDEX IF NOT EXISTS ux_games_install_path ON games(install_path);
                CREATE TABLE IF NOT EXISTS launch_profiles (
                    id TEXT PRIMARY KEY,
                    game_id TEXT NOT NULL,
                    name TEXT NOT NULL,
                    kind INTEGER NOT NULL,
                    arguments TEXT NOT NULL DEFAULT '',
                    executable_path TEXT,
                    working_directory TEXT,
                    is_default INTEGER NOT NULL DEFAULT 0,
                    pre_launch_command TEXT,
                    post_exit_command TEXT,
                    FOREIGN KEY(game_id) REFERENCES games(id) ON DELETE CASCADE
                );
                CREATE TABLE IF NOT EXISTS scan_roots (
                    path TEXT PRIMARY KEY
                );
                CREATE TABLE IF NOT EXISTS play_sessions (
                    id INTEGER PRIMARY KEY AUTOINCREMENT,
                    game_id TEXT NOT NULL,
                    started_at TEXT NOT NULL,
                    seconds INTEGER NOT NULL,
                    FOREIGN KEY(game_id) REFERENCES games(id) ON DELETE CASCADE
                );
                CREATE INDEX IF NOT EXISTS ix_play_sessions_game ON play_sessions(game_id, started_at);
                CREATE TABLE IF NOT EXISTS smart_shelves (
                    id TEXT PRIMARY KEY,
                    name TEXT NOT NULL,
                    query TEXT,
                    platform INTEGER,
                    genre INTEGER,
                    play_status INTEGER,
                    tag TEXT,
                    favorites_only INTEGER NOT NULL DEFAULT 0,
                    unplayed_only INTEGER NOT NULL DEFAULT 0,
                    sort_order INTEGER NOT NULL DEFAULT 0
                );
                """;
            command.ExecuteNonQuery();
            EnsureColumns(connection, "games",
                ("folder", "TEXT"),
                ("summary", "TEXT"),
                ("is_hidden", "INTEGER NOT NULL DEFAULT 0"),
                ("logo_path", "TEXT"),
                ("play_status", "INTEGER NOT NULL DEFAULT 0"),
                ("progress_note", "TEXT"),
                ("tags", "TEXT"),
                ("save_path", "TEXT"),
                ("auto_backup_saves", "INTEGER NOT NULL DEFAULT 0"),
                ("metadata_locked", "INTEGER NOT NULL DEFAULT 0"),
                ("bgm_path", "TEXT"),
                ("screenshots_path", "TEXT"),
                ("disk_size_bytes", "INTEGER NOT NULL DEFAULT 0"),
                ("disk_size_updated_at", "TEXT"),
                ("developer", "TEXT"),
                ("release_year", "INTEGER"),
                ("igdb_id", "TEXT"),
                ("steamgrid_id", "TEXT"));
            EnsureColumns(connection, "launch_profiles",
                ("pre_launch_command", "TEXT"),
                ("post_exit_command", "TEXT"));
            MigrateGenres(connection);
        }
    }

    private static void MigrateGenres(SqliteConnection connection)
    {
        using var versionCommand = connection.CreateCommand();
        versionCommand.CommandText = "PRAGMA user_version";
        var version = Convert.ToInt32(versionCommand.ExecuteScalar());
        if (version >= 2)
            return;

        using var transaction = connection.BeginTransaction();
        var rows = new List<(string Id, string Title, int Legacy)>();
        using (var read = connection.CreateCommand())
        {
            read.Transaction = transaction;
            read.CommandText = "SELECT id, title, genre FROM games";
            using var reader = read.ExecuteReader();
            while (reader.Read())
                rows.Add((reader.GetString(0), reader.GetString(1), reader.GetInt32(2)));
        }

        using (var update = connection.CreateCommand())
        {
            update.Transaction = transaction;
            update.CommandText = "UPDATE games SET genre = $genre WHERE id = $id";
            var genreParameter = update.Parameters.Add("$genre", SqliteType.Integer);
            var idParameter = update.Parameters.Add("$id", SqliteType.Text);
            foreach (var row in rows)
            {
                var classified = GenreMapper.FromTitle(row.Title);
                genreParameter.Value = (int)(classified == Genre.Uncategorized ? GenreMapper.FromLegacy(row.Legacy) : classified);
                idParameter.Value = row.Id;
                update.ExecuteNonQuery();
            }
        }

        using (var mark = connection.CreateCommand())
        {
            mark.Transaction = transaction;
            mark.CommandText = "PRAGMA user_version = 2";
            mark.ExecuteNonQuery();
        }

        transaction.Commit();
    }

    public void UpdateTitle(Guid id, string title)
    {
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = "UPDATE games SET title = $title WHERE id = $id";
            command.Parameters.AddWithValue("$title", title.Trim());
            command.Parameters.AddWithValue("$id", id.ToString("D"));
            command.ExecuteNonQuery();
        }
    }

    public void UpdateHidden(Guid id, bool hidden)
    {
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = "UPDATE games SET is_hidden = $hidden WHERE id = $id";
            command.Parameters.AddWithValue("$hidden", hidden ? 1 : 0);
            command.Parameters.AddWithValue("$id", id.ToString("D"));
            command.ExecuteNonQuery();
        }
    }

    public void UpdateSummary(Guid id, string? summary)
    {
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = "UPDATE games SET summary = $summary WHERE id = $id";
            command.Parameters.AddWithValue("$summary", string.IsNullOrWhiteSpace(summary) ? DBNull.Value : summary.Trim());
            command.Parameters.AddWithValue("$id", id.ToString("D"));
            command.ExecuteNonQuery();
        }
    }

    public void UpdateSortOrders(IReadOnlyList<Guid> orderedIds)
    {
        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction();
            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = "UPDATE games SET sort_order = $sort WHERE id = $id";
            var sort = command.Parameters.Add("$sort", SqliteType.Integer);
            var id = command.Parameters.Add("$id", SqliteType.Text);
            for (var index = 0; index < orderedIds.Count; index++)
            {
                sort.Value = index;
                id.Value = orderedIds[index].ToString("D");
                command.ExecuteNonQuery();
            }

            transaction.Commit();
        }
    }

    public bool UpdateLocation(Guid id, string installPath, string executablePath, string? workingDirectory)
    {
        var install = PathNormalizer.Normalize(installPath);
        lock (_gate)
        {
            using var connection = Open();
            using var conflict = connection.CreateCommand();
            conflict.CommandText = "SELECT id FROM games WHERE install_path = $path COLLATE NOCASE AND id <> $id";
            conflict.Parameters.AddWithValue("$path", install);
            conflict.Parameters.AddWithValue("$id", id.ToString("D"));
            if (conflict.ExecuteScalar() is string)
                return false;

            using var game = connection.CreateCommand();
            game.CommandText =
                """
                UPDATE games
                SET install_path = $install,
                    executable_path = $exe,
                    working_directory = $work
                WHERE id = $id
                """;
            game.Parameters.AddWithValue("$install", install);
            game.Parameters.AddWithValue("$exe", executablePath);
            game.Parameters.AddWithValue("$work", (object?)workingDirectory ?? DBNull.Value);
            game.Parameters.AddWithValue("$id", id.ToString("D"));
            game.ExecuteNonQuery();

            using var profiles = connection.CreateCommand();
            profiles.CommandText = "SELECT id, executable_path FROM launch_profiles WHERE game_id = $id";
            profiles.Parameters.AddWithValue("$id", id.ToString("D"));
            var stale = new List<string>();
            using (var reader = profiles.ExecuteReader())
            {
                while (reader.Read())
                {
                    var profileId = reader.GetString(0);
                    var exe = reader.IsDBNull(1) ? null : reader.GetString(1);
                    if (string.IsNullOrWhiteSpace(exe) || !File.Exists(exe))
                        stale.Add(profileId);
                }
            }

            using var fix = connection.CreateCommand();
            fix.CommandText = "UPDATE launch_profiles SET executable_path = $exe, working_directory = $work WHERE id = $profile";
            var exeParameter = fix.Parameters.AddWithValue("$exe", executablePath);
            var workParameter = fix.Parameters.AddWithValue("$work", (object?)workingDirectory ?? DBNull.Value);
            var profileParameter = fix.Parameters.Add("$profile", SqliteType.Text);
            foreach (var profileId in stale)
            {
                exeParameter.Value = executablePath;
                workParameter.Value = (object?)workingDirectory ?? DBNull.Value;
                profileParameter.Value = profileId;
                fix.ExecuteNonQuery();
            }

            return true;
        }
    }

    public void UpdateFolder(Guid id, string? folder)
    {
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = "UPDATE games SET folder = $folder WHERE id = $id";
            command.Parameters.AddWithValue("$folder", string.IsNullOrWhiteSpace(folder) ? DBNull.Value : folder.Trim());
            command.Parameters.AddWithValue("$id", id.ToString("D"));
            command.ExecuteNonQuery();
        }
    }

    public IReadOnlyList<GameRecord> ListGames()
    {
        lock (_gate)
        {
            using var connection = Open();
            var games = ReadGames(connection);
            AttachProfiles(connection, games);
            return games;
        }
    }

    public GameRecord? Get(Guid id)
    {
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = "SELECT * FROM games WHERE id = $id";
            command.Parameters.AddWithValue("$id", id.ToString("D"));
            using var reader = command.ExecuteReader();
            if (!reader.Read())
                return null;
            var game = ReadGame(reader);
            reader.Close();
            AttachProfiles(connection, [game]);
            return game;
        }
    }

    public LibraryAddResult AddOrUpgrade(DetectedGame detected, Genre? genreOverride = null)
    {
        var genre = genreOverride ?? detected.Genre;
        if (genreOverride is null && genre == Genre.Uncategorized)
        {
            var guessed = GenreMapper.FromTitle(detected.Title);
            if (guessed != Genre.Uncategorized)
                genre = guessed;
        }
        var install = PathNormalizer.Normalize(detected.InstallPath);
        lock (_gate)
        {
            using var connection = Open();
            var existing = FindByPath(connection, install);
            if (existing is null && !string.IsNullOrWhiteSpace(detected.PlatformAppId))
                existing = FindByAppId(connection, detected.PlatformAppId);
            if (existing is null)
            {
                var game = new GameRecord
                {
                    Id = Guid.NewGuid(),
                    Title = detected.Title.Trim(),
                    Platform = detected.Platform,
                    Genre = genre,
                    InstallPath = install,
                    ExecutablePath = detected.ExecutablePath,
                    WorkingDirectory = detected.WorkingDirectory,
                    PlatformAppId = detected.PlatformAppId,
                    AddedAt = DateTimeOffset.Now,
                    SortOrder = NextSort(connection),
                };
                InsertGame(connection, game);
                foreach (var profile in LaunchProfileFactory.Create(game.Id, detected))
                    InsertProfile(connection, profile);
                return LibraryAddResult.Added;
            }

            var changed = false;
            if (string.IsNullOrWhiteSpace(existing.PlatformAppId) && !string.IsNullOrWhiteSpace(detected.PlatformAppId))
            {
                existing.Platform = detected.Platform;
                existing.PlatformAppId = detected.PlatformAppId;
                changed = true;
            }

            if (string.IsNullOrWhiteSpace(existing.ExecutablePath) && !string.IsNullOrWhiteSpace(detected.ExecutablePath))
            {
                existing.ExecutablePath = detected.ExecutablePath;
                existing.WorkingDirectory ??= detected.WorkingDirectory;
                changed = true;
            }

            if (existing.Genre == Genre.Uncategorized && genre != Genre.Uncategorized)
            {
                existing.Genre = genre;
                changed = true;
            }

            if (changed)
                UpdateGame(connection, existing);

            AttachProfiles(connection, [existing]);
            foreach (var profile in LaunchProfileFactory.Create(existing.Id, detected))
            {
                if (existing.Profiles.Any(item => item.Kind == profile.Kind))
                    continue;
                profile.IsDefault = existing.Profiles.Count == 0;
                InsertProfile(connection, profile);
            }

            return LibraryAddResult.Updated;
        }
    }

    public void UpdateGenre(Guid id, Genre genre)
    {
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = "UPDATE games SET genre = $genre WHERE id = $id";
            command.Parameters.AddWithValue("$genre", (int)genre);
            command.Parameters.AddWithValue("$id", id.ToString("D"));
            command.ExecuteNonQuery();
        }
    }

    public void UpdateFavorite(Guid id, bool favorite)
    {
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = "UPDATE games SET is_favorite = $favorite WHERE id = $id";
            command.Parameters.AddWithValue("$favorite", favorite ? 1 : 0);
            command.Parameters.AddWithValue("$id", id.ToString("D"));
            command.ExecuteNonQuery();
        }
    }

    public void UpdateMetadata(Guid id, Genre genre, string? coverPath, string? heroPath)
    {
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText =
                """
                UPDATE games
                SET genre = CASE WHEN genre = $uncategorized THEN $genre ELSE genre END,
                    cover_path = COALESCE(cover_path, $cover),
                    hero_path = COALESCE(hero_path, $hero)
                WHERE id = $id
                """;
            command.Parameters.AddWithValue("$uncategorized", (int)Genre.Uncategorized);
            command.Parameters.AddWithValue("$genre", (int)genre);
            command.Parameters.AddWithValue("$cover", (object?)coverPath ?? DBNull.Value);
            command.Parameters.AddWithValue("$hero", (object?)heroPath ?? DBNull.Value);
            command.Parameters.AddWithValue("$id", id.ToString("D"));
            command.ExecuteNonQuery();
        }
    }

    public void MarkLaunched(Guid id)
    {
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = "UPDATE games SET last_played_at = $played WHERE id = $id";
            command.Parameters.AddWithValue("$played", DateTimeOffset.Now.ToString("O"));
            command.Parameters.AddWithValue("$id", id.ToString("D"));
            command.ExecuteNonQuery();
        }
    }

    public void RecordSession(Guid id, DateTimeOffset startedAt, long seconds)
    {
        if (seconds <= 0)
            return;
        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction();
            using (var insert = connection.CreateCommand())
            {
                insert.Transaction = transaction;
                insert.CommandText = "INSERT INTO play_sessions (game_id, started_at, seconds) VALUES ($id, $started, $seconds)";
                insert.Parameters.AddWithValue("$id", id.ToString("D"));
                insert.Parameters.AddWithValue("$started", SessionTime(startedAt));
                insert.Parameters.AddWithValue("$seconds", seconds);
                insert.ExecuteNonQuery();
            }

            using (var total = connection.CreateCommand())
            {
                total.Transaction = transaction;
                total.CommandText = "UPDATE games SET play_time_seconds = play_time_seconds + $seconds WHERE id = $id";
                total.Parameters.AddWithValue("$seconds", seconds);
                total.Parameters.AddWithValue("$id", id.ToString("D"));
                total.ExecuteNonQuery();
            }

            transaction.Commit();
        }
    }

    public PlaySession? LastSession(Guid id)
    {
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = "SELECT started_at, seconds FROM play_sessions WHERE game_id = $id ORDER BY started_at DESC LIMIT 1";
            command.Parameters.AddWithValue("$id", id.ToString("D"));
            using var reader = command.ExecuteReader();
            if (!reader.Read())
                return null;
            return new PlaySession(id, DateTimeOffset.Parse(reader.GetString(0)), reader.GetInt64(1));
        }
    }

    public long SecondsSince(Guid id, DateTimeOffset since)
    {
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = "SELECT COALESCE(SUM(seconds), 0) FROM play_sessions WHERE game_id = $id AND started_at >= $since";
            command.Parameters.AddWithValue("$id", id.ToString("D"));
            command.Parameters.AddWithValue("$since", SessionTime(since));
            return Convert.ToInt64(command.ExecuteScalar());
        }
    }

    public IReadOnlyList<PlaySession> ListSessions(DateTimeOffset? since = null)
    {
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            if (since is { } cutoff)
            {
                command.CommandText = "SELECT game_id, started_at, seconds FROM play_sessions WHERE started_at >= $since ORDER BY started_at DESC";
                command.Parameters.AddWithValue("$since", SessionTime(cutoff));
            }
            else
            {
                command.CommandText = "SELECT game_id, started_at, seconds FROM play_sessions ORDER BY started_at DESC";
            }

            using var reader = command.ExecuteReader();
            var list = new List<PlaySession>();
            while (reader.Read())
            {
                list.Add(new PlaySession(
                    Guid.Parse(reader.GetString(0)),
                    DateTimeOffset.Parse(reader.GetString(1)),
                    reader.GetInt64(2)));
            }

            return list;
        }
    }

    public void UpdatePlayStatus(Guid id, PlayStatus status)
    {
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = "UPDATE games SET play_status = $status WHERE id = $id";
            command.Parameters.AddWithValue("$status", (int)status);
            command.Parameters.AddWithValue("$id", id.ToString("D"));
            command.ExecuteNonQuery();
        }
    }

    public void UpdateProgressNote(Guid id, string? note)
    {
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = "UPDATE games SET progress_note = $note WHERE id = $id";
            command.Parameters.AddWithValue("$note", string.IsNullOrWhiteSpace(note) ? DBNull.Value : note.Trim());
            command.Parameters.AddWithValue("$id", id.ToString("D"));
            command.ExecuteNonQuery();
        }
    }

    public void UpdateTags(Guid id, IReadOnlyList<string> tags)
    {
        var cleaned = tags
            .Select(tag => tag.Trim())
            .Where(tag => tag.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        var serialized = cleaned.Count == 0 ? null : JsonSerializer.Serialize(cleaned);
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = "UPDATE games SET tags = $tags WHERE id = $id";
            command.Parameters.AddWithValue("$tags", (object?)serialized ?? DBNull.Value);
            command.Parameters.AddWithValue("$id", id.ToString("D"));
            command.ExecuteNonQuery();
        }
    }

    public void UpdateSaveConfig(Guid id, string? savePath, bool autoBackup)
    {
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = "UPDATE games SET save_path = $path, auto_backup_saves = $auto WHERE id = $id";
            command.Parameters.AddWithValue("$path", string.IsNullOrWhiteSpace(savePath) ? DBNull.Value : savePath.Trim());
            command.Parameters.AddWithValue("$auto", autoBackup ? 1 : 0);
            command.Parameters.AddWithValue("$id", id.ToString("D"));
            command.ExecuteNonQuery();
        }
    }

    public void UpdateBgmPath(Guid id, string? bgmPath)
    {
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = "UPDATE games SET bgm_path = $path WHERE id = $id";
            command.Parameters.AddWithValue("$path", string.IsNullOrWhiteSpace(bgmPath) ? DBNull.Value : bgmPath.Trim());
            command.Parameters.AddWithValue("$id", id.ToString("D"));
            command.ExecuteNonQuery();
        }
    }

    public void UpdateScreenshotsPath(Guid id, string? screenshotsPath)
    {
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = "UPDATE games SET screenshots_path = $path WHERE id = $id";
            command.Parameters.AddWithValue("$path", string.IsNullOrWhiteSpace(screenshotsPath) ? DBNull.Value : screenshotsPath.Trim());
            command.Parameters.AddWithValue("$id", id.ToString("D"));
            command.ExecuteNonQuery();
        }
    }

    public void UpdateDiskSize(Guid id, long bytes, DateTimeOffset updatedAt)
    {
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = "UPDATE games SET disk_size_bytes = $bytes, disk_size_updated_at = $updated WHERE id = $id";
            command.Parameters.AddWithValue("$bytes", bytes);
            command.Parameters.AddWithValue("$updated", updatedAt.ToString("O"));
            command.Parameters.AddWithValue("$id", id.ToString("D"));
            command.ExecuteNonQuery();
        }
    }

    public bool MergeGames(Guid primaryId, Guid duplicateId)
    {
        if (primaryId == duplicateId)
            return false;

        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction();

            var primary = LoadGame(connection, transaction, primaryId);
            var duplicate = LoadGame(connection, transaction, duplicateId);
            if (primary is null || duplicate is null)
                return false;

            var primaryProfiles = LoadProfiles(connection, transaction, primaryId);
            var duplicateProfiles = LoadProfiles(connection, transaction, duplicateId);

            primary.PlayTimeSeconds += duplicate.PlayTimeSeconds;
            if (duplicate.LastPlayedAt is { } duplicatePlayed
                && (primary.LastPlayedAt is null || duplicatePlayed > primary.LastPlayedAt))
                primary.LastPlayedAt = duplicatePlayed;

            var tags = new List<string>(primary.Tags);
            foreach (var tag in duplicate.Tags)
            {
                if (!tags.Contains(tag, StringComparer.OrdinalIgnoreCase))
                    tags.Add(tag);
            }
            primary.Tags = tags;

            primary.IsFavorite = primary.IsFavorite || duplicate.IsFavorite;
            primary.CoverPath = FirstFilled(primary.CoverPath, duplicate.CoverPath);
            primary.HeroPath = FirstFilled(primary.HeroPath, duplicate.HeroPath);
            primary.LogoPath = FirstFilled(primary.LogoPath, duplicate.LogoPath);
            primary.Summary = FirstFilled(primary.Summary, duplicate.Summary);
            primary.ProgressNote = FirstFilled(primary.ProgressNote, duplicate.ProgressNote);
            primary.SavePath = FirstFilled(primary.SavePath, duplicate.SavePath);
            primary.BgmPath = FirstFilled(primary.BgmPath, duplicate.BgmPath);
            primary.ScreenshotsPath = FirstFilled(primary.ScreenshotsPath, duplicate.ScreenshotsPath);
            primary.Developer = FirstFilled(primary.Developer, duplicate.Developer);
            primary.ReleaseYear ??= duplicate.ReleaseYear;
            primary.IgdbId = FirstFilled(primary.IgdbId, duplicate.IgdbId);
            primary.SteamGridId = FirstFilled(primary.SteamGridId, duplicate.SteamGridId);

            using (var sessions = connection.CreateCommand())
            {
                sessions.Transaction = transaction;
                sessions.CommandText = "UPDATE play_sessions SET game_id = $primary WHERE game_id = $dup";
                sessions.Parameters.AddWithValue("$primary", primaryId.ToString("D"));
                sessions.Parameters.AddWithValue("$dup", duplicateId.ToString("D"));
                sessions.ExecuteNonQuery();
            }

            var platformSuffix = duplicate.Platform.ToString();
            using (var profiles = connection.CreateCommand())
            {
                profiles.Transaction = transaction;
                profiles.CommandText = "UPDATE launch_profiles SET game_id = $primary, is_default = 0, name = $name WHERE id = $profile";
                profiles.Parameters.AddWithValue("$primary", primaryId.ToString("D"));
                var nameParameter = profiles.Parameters.Add("$name", SqliteType.Text);
                var profileParameter = profiles.Parameters.Add("$profile", SqliteType.Text);
                foreach (var profile in duplicateProfiles)
                {
                    var name = profile.Name;
                    if (primaryProfiles.Any(item => string.Equals(item.Name, name, StringComparison.OrdinalIgnoreCase)))
                        name = $"{name} ({platformSuffix})";
                    nameParameter.Value = name;
                    profileParameter.Value = profile.Id.ToString("D");
                    profiles.ExecuteNonQuery();
                    primaryProfiles.Add(new LaunchProfileRecord { Id = profile.Id, Name = name });
                }
            }

            UpdateGame(connection, primary, transaction);

            using (var delete = connection.CreateCommand())
            {
                delete.Transaction = transaction;
                delete.CommandText = "DELETE FROM games WHERE id = $dup";
                delete.Parameters.AddWithValue("$dup", duplicateId.ToString("D"));
                delete.ExecuteNonQuery();
            }

            transaction.Commit();
            return true;
        }
    }

    public void UpdateMetadataLock(Guid id, bool locked)
    {
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = "UPDATE games SET metadata_locked = $locked WHERE id = $id";
            command.Parameters.AddWithValue("$locked", locked ? 1 : 0);
            command.Parameters.AddWithValue("$id", id.ToString("D"));
            command.ExecuteNonQuery();
        }
    }

    /// <summary>
    /// Fills external-provider fields (IGDB / SteamGridDB). Non-empty incoming
    /// values win; empty ones keep what's stored. Respects the metadata lock
    /// unless <paramref name="force"/> is set (manual user action).
    /// </summary>
    public void UpdateExternalMetadata(
        Guid id,
        string? developer = null,
        int? releaseYear = null,
        string? igdbId = null,
        string? steamGridId = null,
        bool force = false)
    {
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText =
                """
                UPDATE games
                SET developer = CASE WHEN $developer IS NOT NULL THEN $developer ELSE developer END,
                    release_year = CASE WHEN $year IS NOT NULL THEN $year ELSE release_year END,
                    igdb_id = CASE WHEN $igdb IS NOT NULL THEN $igdb ELSE igdb_id END,
                    steamgrid_id = CASE WHEN $sgdb IS NOT NULL THEN $sgdb ELSE steamgrid_id END
                WHERE id = $id AND ($force = 1 OR metadata_locked = 0)
                """;
            command.Parameters.AddWithValue("$developer", string.IsNullOrWhiteSpace(developer) ? DBNull.Value : developer.Trim());
            command.Parameters.AddWithValue("$year", releaseYear is { } year ? (object)year : DBNull.Value);
            command.Parameters.AddWithValue("$igdb", string.IsNullOrWhiteSpace(igdbId) ? DBNull.Value : igdbId.Trim());
            command.Parameters.AddWithValue("$sgdb", string.IsNullOrWhiteSpace(steamGridId) ? DBNull.Value : steamGridId.Trim());
            command.Parameters.AddWithValue("$force", force ? 1 : 0);
            command.Parameters.AddWithValue("$id", id.ToString("D"));
            command.ExecuteNonQuery();
        }
    }

    public void UpdateCustomArtwork(
        Guid id,
        string? coverPath = null,
        string? heroPath = null,
        string? logoPath = null,
        bool setCover = false,
        bool setHero = false,
        bool setLogo = false)
    {
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText =
                """
                UPDATE games
                SET cover_path = CASE WHEN $setCover = 1 THEN $cover ELSE cover_path END,
                    hero_path = CASE WHEN $setHero = 1 THEN $hero ELSE hero_path END,
                    logo_path = CASE WHEN $setLogo = 1 THEN $logo ELSE logo_path END
                WHERE id = $id
                """;
            command.Parameters.AddWithValue("$setCover", setCover ? 1 : 0);
            command.Parameters.AddWithValue("$setHero", setHero ? 1 : 0);
            command.Parameters.AddWithValue("$setLogo", setLogo ? 1 : 0);
            command.Parameters.AddWithValue("$cover", string.IsNullOrWhiteSpace(coverPath) ? DBNull.Value : coverPath);
            command.Parameters.AddWithValue("$hero", string.IsNullOrWhiteSpace(heroPath) ? DBNull.Value : heroPath);
            command.Parameters.AddWithValue("$logo", string.IsNullOrWhiteSpace(logoPath) ? DBNull.Value : logoPath);
            command.Parameters.AddWithValue("$id", id.ToString("D"));
            command.ExecuteNonQuery();
        }
    }

    public IReadOnlyList<SmartShelfRecord> ListSmartShelves()
    {
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = "SELECT * FROM smart_shelves ORDER BY sort_order, name";
            using var reader = command.ExecuteReader();
            var list = new List<SmartShelfRecord>();
            while (reader.Read())
            {
                list.Add(new SmartShelfRecord
                {
                    Id = Guid.Parse(reader.GetString(reader.GetOrdinal("id"))),
                    Name = reader.GetString(reader.GetOrdinal("name")),
                    Query = OptionalString(reader, "query"),
                    Platform = OptionalInt(reader, "platform") is int p ? (GamePlatform)p : null,
                    Genre = OptionalInt(reader, "genre") is int g ? (Genre)g : null,
                    PlayStatus = OptionalInt(reader, "play_status") is int ps ? (PlayStatus)ps : null,
                    Tag = OptionalString(reader, "tag"),
                    FavoritesOnly = reader.GetInt32(reader.GetOrdinal("favorites_only")) != 0,
                    UnplayedOnly = reader.GetInt32(reader.GetOrdinal("unplayed_only")) != 0,
                    SortOrder = reader.GetInt32(reader.GetOrdinal("sort_order")),
                });
            }

            return list;
        }
    }

    public void SaveSmartShelf(SmartShelfRecord shelf)
    {
        if (shelf.Id == Guid.Empty)
            shelf.Id = Guid.NewGuid();
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText =
                """
                INSERT INTO smart_shelves (
                    id, name, query, platform, genre, play_status, tag, favorites_only, unplayed_only, sort_order)
                VALUES (
                    $id, $name, $query, $platform, $genre, $status, $tag, $fav, $unplayed, $sort)
                ON CONFLICT(id) DO UPDATE SET
                    name = excluded.name,
                    query = excluded.query,
                    platform = excluded.platform,
                    genre = excluded.genre,
                    play_status = excluded.play_status,
                    tag = excluded.tag,
                    favorites_only = excluded.favorites_only,
                    unplayed_only = excluded.unplayed_only,
                    sort_order = excluded.sort_order
                """;
            command.Parameters.AddWithValue("$id", shelf.Id.ToString("D"));
            command.Parameters.AddWithValue("$name", shelf.Name.Trim());
            command.Parameters.AddWithValue("$query", string.IsNullOrWhiteSpace(shelf.Query) ? DBNull.Value : shelf.Query.Trim());
            command.Parameters.AddWithValue("$platform", shelf.Platform is { } p ? (object)(int)p : DBNull.Value);
            command.Parameters.AddWithValue("$genre", shelf.Genre is { } g ? (object)(int)g : DBNull.Value);
            command.Parameters.AddWithValue("$status", shelf.PlayStatus is { } ps ? (object)(int)ps : DBNull.Value);
            command.Parameters.AddWithValue("$tag", string.IsNullOrWhiteSpace(shelf.Tag) ? DBNull.Value : shelf.Tag.Trim());
            command.Parameters.AddWithValue("$fav", shelf.FavoritesOnly ? 1 : 0);
            command.Parameters.AddWithValue("$unplayed", shelf.UnplayedOnly ? 1 : 0);
            command.Parameters.AddWithValue("$sort", shelf.SortOrder);
            command.ExecuteNonQuery();
        }
    }

    public void DeleteSmartShelf(Guid id)
    {
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = "DELETE FROM smart_shelves WHERE id = $id";
            command.Parameters.AddWithValue("$id", id.ToString("D"));
            command.ExecuteNonQuery();
        }
    }

    private static string SessionTime(DateTimeOffset value) => value.ToUniversalTime().ToString("O");

    public void UpdateIdentity(Guid id, GamePlatform platform, string appId)
    {
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = "UPDATE games SET platform = $platform, platform_app_id = $app WHERE id = $id";
            command.Parameters.AddWithValue("$platform", (int)platform);
            command.Parameters.AddWithValue("$app", appId);
            command.Parameters.AddWithValue("$id", id.ToString("D"));
            command.ExecuteNonQuery();
        }
    }

    public void UpdateArtwork(
        Guid id,
        Genre genre,
        string? coverPath,
        string? heroPath,
        bool replaceCover,
        bool replaceHero,
        string? summary = null,
        string? logoPath = null,
        bool replaceLogo = false,
        bool force = false)
    {
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText =
                """
                UPDATE games
                SET genre = CASE WHEN $force = 1 AND $genre <> $uncategorized THEN $genre WHEN genre = $uncategorized THEN $genre ELSE genre END,
                    cover_path = CASE WHEN $replaceCover = 1 THEN $cover ELSE COALESCE(cover_path, $cover) END,
                    hero_path = CASE WHEN $replaceHero = 1 THEN $hero ELSE COALESCE(hero_path, $hero) END,
                    logo_path = CASE WHEN $replaceLogo = 1 THEN $logo ELSE COALESCE(logo_path, $logo) END,
                    summary = CASE WHEN $force = 1 AND $summary IS NOT NULL THEN $summary ELSE COALESCE($summary, summary) END
                WHERE id = $id AND ($force = 1 OR metadata_locked = 0)
                """;
            command.Parameters.AddWithValue("$uncategorized", (int)Genre.Uncategorized);
            command.Parameters.AddWithValue("$genre", (int)genre);
            command.Parameters.AddWithValue("$cover", (object?)coverPath ?? DBNull.Value);
            command.Parameters.AddWithValue("$hero", (object?)heroPath ?? DBNull.Value);
            command.Parameters.AddWithValue("$logo", (object?)logoPath ?? DBNull.Value);
            command.Parameters.AddWithValue("$summary", string.IsNullOrWhiteSpace(summary) ? DBNull.Value : summary.Trim());
            command.Parameters.AddWithValue("$replaceCover", replaceCover ? 1 : 0);
            command.Parameters.AddWithValue("$replaceHero", replaceHero ? 1 : 0);
            command.Parameters.AddWithValue("$replaceLogo", replaceLogo ? 1 : 0);
            command.Parameters.AddWithValue("$force", force ? 1 : 0);
            command.Parameters.AddWithValue("$id", id.ToString("D"));
            command.ExecuteNonQuery();
        }
    }

    public void DeleteGame(Guid id)
    {
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = "DELETE FROM games WHERE id = $id";
            command.Parameters.AddWithValue("$id", id.ToString("D"));
            command.ExecuteNonQuery();
        }
    }

    public void InsertProfile(LaunchProfileRecord profile)
    {
        lock (_gate)
        {
            using var connection = Open();
            if (profile.IsDefault)
                ClearDefault(connection, profile.GameId);
            InsertProfile(connection, profile);
        }
    }

    public void UpdateProfile(LaunchProfileRecord profile)
    {
        lock (_gate)
        {
            using var connection = Open();
            if (profile.IsDefault)
                ClearDefault(connection, profile.GameId);
            using var command = connection.CreateCommand();
            command.CommandText =
                """
                UPDATE launch_profiles
                SET name = $name,
                    kind = $kind,
                    arguments = $arguments,
                    executable_path = $exe,
                    working_directory = $work,
                    is_default = $isDefault,
                    pre_launch_command = $preLaunch,
                    post_exit_command = $postExit
                WHERE id = $id
                """;
            BindProfile(command, profile);
            command.ExecuteNonQuery();
        }
    }

    public void DeleteProfile(Guid gameId, Guid profileId)
    {
        lock (_gate)
        {
            using var connection = Open();
            using var count = connection.CreateCommand();
            count.CommandText = "SELECT COUNT(*) FROM launch_profiles WHERE game_id = $game";
            count.Parameters.AddWithValue("$game", gameId.ToString("D"));
            var total = Convert.ToInt32(count.ExecuteScalar());
            if (total <= 1)
                throw new InvalidOperationException("至少留一个启动方案。");

            using var lookup = connection.CreateCommand();
            lookup.CommandText = "SELECT is_default FROM launch_profiles WHERE id = $id";
            lookup.Parameters.AddWithValue("$id", profileId.ToString("D"));
            var wasDefault = Convert.ToInt32(lookup.ExecuteScalar() ?? 0) == 1;

            using var delete = connection.CreateCommand();
            delete.CommandText = "DELETE FROM launch_profiles WHERE id = $id";
            delete.Parameters.AddWithValue("$id", profileId.ToString("D"));
            delete.ExecuteNonQuery();

            if (!wasDefault)
                return;

            using var promote = connection.CreateCommand();
            promote.CommandText =
                """
                UPDATE launch_profiles
                SET is_default = 1
                WHERE id = (SELECT id FROM launch_profiles WHERE game_id = $game LIMIT 1)
                """;
            promote.Parameters.AddWithValue("$game", gameId.ToString("D"));
            promote.ExecuteNonQuery();
        }
    }

    public IReadOnlyList<string> ListRoots()
    {
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = "SELECT path FROM scan_roots ORDER BY path";
            using var reader = command.ExecuteReader();
            var roots = new List<string>();
            while (reader.Read())
                roots.Add(reader.GetString(0));
            return roots;
        }
    }

    public void AddRoot(string path)
    {
        var normalized = PathNormalizer.Normalize(path);
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = "INSERT OR IGNORE INTO scan_roots(path) VALUES ($path)";
            command.Parameters.AddWithValue("$path", normalized);
            command.ExecuteNonQuery();
        }
    }

    public void RemoveRoot(string path)
    {
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = "DELETE FROM scan_roots WHERE path = $path";
            command.Parameters.AddWithValue("$path", PathNormalizer.Normalize(path));
            command.ExecuteNonQuery();
        }
    }

    private SqliteConnection Open()
    {
        var builder = new SqliteConnectionStringBuilder
        {
            DataSource = _path,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Cache = SqliteCacheMode.Shared,
            DefaultTimeout = 5,
        };
        var connection = new SqliteConnection(builder.ConnectionString);
        connection.Open();
        using var pragma = connection.CreateCommand();
        pragma.CommandText = "PRAGMA foreign_keys = ON; PRAGMA journal_mode = WAL;";
        pragma.ExecuteNonQuery();
        return connection;
    }

    private static List<GameRecord> ReadGames(SqliteConnection connection)
    {
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT * FROM games ORDER BY sort_order, title";
        using var reader = command.ExecuteReader();
        var games = new List<GameRecord>();
        while (reader.Read())
            games.Add(ReadGame(reader));
        return games;
    }

    private static GameRecord? FindByAppId(SqliteConnection connection, string appId)
    {
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT * FROM games WHERE platform_app_id = $app COLLATE NOCASE LIMIT 1";
        command.Parameters.AddWithValue("$app", appId);
        using var reader = command.ExecuteReader();
        return reader.Read() ? ReadGame(reader) : null;
    }

    private static GameRecord? FindByPath(SqliteConnection connection, string path)
    {
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT * FROM games WHERE install_path = $path COLLATE NOCASE";
        command.Parameters.AddWithValue("$path", path);
        using var reader = command.ExecuteReader();
        return reader.Read() ? ReadGame(reader) : null;
    }

    private static void AttachProfiles(SqliteConnection connection, IReadOnlyList<GameRecord> games)
    {
        if (games.Count == 0)
            return;
        var map = games.ToDictionary(game => game.Id);
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT * FROM launch_profiles";
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            var profile = ReadProfile(reader);
            if (map.TryGetValue(profile.GameId, out var game))
                game.Profiles.Add(profile);
        }

        foreach (var game in games)
        {
            game.Profiles.Sort((left, right) =>
            {
                var byDefault = right.IsDefault.CompareTo(left.IsDefault);
                return byDefault != 0 ? byDefault : string.Compare(left.Name, right.Name, StringComparison.CurrentCultureIgnoreCase);
            });
        }
    }

    private static void InsertGame(SqliteConnection connection, GameRecord game)
    {
        using var command = connection.CreateCommand();
        command.CommandText =
            """
            INSERT INTO games (
                id, title, platform, genre, install_path, executable_path, working_directory,
                platform_app_id, cover_path, hero_path, logo_path, added_at, last_played_at,
                play_time_seconds, is_favorite, sort_order, folder, summary, is_hidden,
                play_status, progress_note, tags, save_path, auto_backup_saves, metadata_locked,
                bgm_path, screenshots_path, disk_size_bytes, disk_size_updated_at,
                developer, release_year, igdb_id, steamgrid_id)
            VALUES (
                $id, $title, $platform, $genre, $install, $exe, $work,
                $appId, $cover, $hero, $logo, $added, $played,
                $play, $favorite, $sort, $folder, $summary, $hidden,
                $playStatus, $progressNote, $tags, $savePath, $autoBackup, $metadataLocked,
                $bgmPath, $screenshotsPath, $diskSizeBytes, $diskSizeUpdatedAt,
                $developer, $releaseYear, $igdbId, $steamGridId)
            """;
        BindGame(command, game);
        command.ExecuteNonQuery();
    }

    private static GameRecord? LoadGame(SqliteConnection connection, SqliteTransaction transaction, Guid id)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT * FROM games WHERE id = $id";
        command.Parameters.AddWithValue("$id", id.ToString("D"));
        using var reader = command.ExecuteReader();
        return reader.Read() ? ReadGame(reader) : null;
    }

    private static List<LaunchProfileRecord> LoadProfiles(SqliteConnection connection, SqliteTransaction transaction, Guid gameId)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT * FROM launch_profiles WHERE game_id = $game";
        command.Parameters.AddWithValue("$game", gameId.ToString("D"));
        using var reader = command.ExecuteReader();
        var profiles = new List<LaunchProfileRecord>();
        while (reader.Read())
            profiles.Add(ReadProfile(reader));
        return profiles;
    }

    private static string? FirstFilled(string? current, string? candidate) =>
        string.IsNullOrWhiteSpace(current) && !string.IsNullOrWhiteSpace(candidate) ? candidate : current;

    private static void UpdateGame(SqliteConnection connection, GameRecord game, SqliteTransaction? transaction = null)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText =
            """
            UPDATE games SET
                title = $title,
                platform = $platform,
                genre = $genre,
                install_path = $install,
                executable_path = $exe,
                working_directory = $work,
                platform_app_id = $appId,
                cover_path = $cover,
                hero_path = $hero,
                logo_path = $logo,
                added_at = $added,
                last_played_at = $played,
                play_time_seconds = $play,
                is_favorite = $favorite,
                sort_order = $sort,
                folder = $folder,
                summary = $summary,
                is_hidden = $hidden,
                play_status = $playStatus,
                progress_note = $progressNote,
                tags = $tags,
                save_path = $savePath,
                auto_backup_saves = $autoBackup,
                metadata_locked = $metadataLocked,
                bgm_path = $bgmPath,
                screenshots_path = $screenshotsPath,
                disk_size_bytes = $diskSizeBytes,
                disk_size_updated_at = $diskSizeUpdatedAt,
                developer = $developer,
                release_year = $releaseYear,
                igdb_id = $igdbId,
                steamgrid_id = $steamGridId
            WHERE id = $id
            """;
        BindGame(command, game);
        command.ExecuteNonQuery();
    }

    private static void InsertProfile(SqliteConnection connection, LaunchProfileRecord profile)
    {
        using var command = connection.CreateCommand();
        command.CommandText =
            """
            INSERT INTO launch_profiles (
                id, game_id, name, kind, arguments, executable_path, working_directory, is_default,
                pre_launch_command, post_exit_command)
            VALUES (
                $id, $game, $name, $kind, $arguments, $exe, $work, $isDefault,
                $preLaunch, $postExit)
            """;
        BindProfile(command, profile);
        command.Parameters.AddWithValue("$game", profile.GameId.ToString("D"));
        command.ExecuteNonQuery();
    }

    private static void ClearDefault(SqliteConnection connection, Guid gameId)
    {
        using var command = connection.CreateCommand();
        command.CommandText = "UPDATE launch_profiles SET is_default = 0 WHERE game_id = $game";
        command.Parameters.AddWithValue("$game", gameId.ToString("D"));
        command.ExecuteNonQuery();
    }

    private static int NextSort(SqliteConnection connection)
    {
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT COALESCE(MAX(sort_order), 0) + 1 FROM games";
        return Convert.ToInt32(command.ExecuteScalar());
    }

    private static void BindGame(SqliteCommand command, GameRecord game)
    {
        command.Parameters.AddWithValue("$id", game.Id.ToString("D"));
        command.Parameters.AddWithValue("$title", game.Title);
        command.Parameters.AddWithValue("$platform", (int)game.Platform);
        command.Parameters.AddWithValue("$genre", (int)game.Genre);
        command.Parameters.AddWithValue("$install", game.InstallPath);
        command.Parameters.AddWithValue("$exe", (object?)game.ExecutablePath ?? DBNull.Value);
        command.Parameters.AddWithValue("$work", (object?)game.WorkingDirectory ?? DBNull.Value);
        command.Parameters.AddWithValue("$appId", (object?)game.PlatformAppId ?? DBNull.Value);
        command.Parameters.AddWithValue("$cover", (object?)game.CoverPath ?? DBNull.Value);
        command.Parameters.AddWithValue("$hero", (object?)game.HeroPath ?? DBNull.Value);
        command.Parameters.AddWithValue("$logo", (object?)game.LogoPath ?? DBNull.Value);
        command.Parameters.AddWithValue("$added", game.AddedAt.ToString("O"));
        command.Parameters.AddWithValue("$played", game.LastPlayedAt?.ToString("O") ?? (object)DBNull.Value);
        command.Parameters.AddWithValue("$play", game.PlayTimeSeconds);
        command.Parameters.AddWithValue("$favorite", game.IsFavorite ? 1 : 0);
        command.Parameters.AddWithValue("$sort", game.SortOrder);
        command.Parameters.AddWithValue("$folder", string.IsNullOrWhiteSpace(game.Folder) ? DBNull.Value : game.Folder);
        command.Parameters.AddWithValue("$summary", string.IsNullOrWhiteSpace(game.Summary) ? DBNull.Value : game.Summary);
        command.Parameters.AddWithValue("$hidden", game.IsHidden ? 1 : 0);
        command.Parameters.AddWithValue("$playStatus", (int)game.PlayStatus);
        command.Parameters.AddWithValue("$progressNote", string.IsNullOrWhiteSpace(game.ProgressNote) ? DBNull.Value : game.ProgressNote.Trim());
        command.Parameters.AddWithValue("$tags", game.Tags.Count == 0 ? DBNull.Value : JsonSerializer.Serialize(game.Tags));
        command.Parameters.AddWithValue("$savePath", string.IsNullOrWhiteSpace(game.SavePath) ? DBNull.Value : game.SavePath.Trim());
        command.Parameters.AddWithValue("$autoBackup", game.AutoBackupSaves ? 1 : 0);
        command.Parameters.AddWithValue("$metadataLocked", game.MetadataLocked ? 1 : 0);
        command.Parameters.AddWithValue("$bgmPath", string.IsNullOrWhiteSpace(game.BgmPath) ? DBNull.Value : game.BgmPath);
        command.Parameters.AddWithValue("$screenshotsPath", string.IsNullOrWhiteSpace(game.ScreenshotsPath) ? DBNull.Value : game.ScreenshotsPath);
        command.Parameters.AddWithValue("$diskSizeBytes", game.DiskSizeBytes);
        command.Parameters.AddWithValue("$diskSizeUpdatedAt", game.DiskSizeUpdatedAt?.ToString("O") ?? (object)DBNull.Value);
        command.Parameters.AddWithValue("$developer", string.IsNullOrWhiteSpace(game.Developer) ? DBNull.Value : game.Developer.Trim());
        command.Parameters.AddWithValue("$releaseYear", game.ReleaseYear is { } year ? (object)year : DBNull.Value);
        command.Parameters.AddWithValue("$igdbId", string.IsNullOrWhiteSpace(game.IgdbId) ? DBNull.Value : game.IgdbId.Trim());
        command.Parameters.AddWithValue("$steamGridId", string.IsNullOrWhiteSpace(game.SteamGridId) ? DBNull.Value : game.SteamGridId.Trim());
    }

    private static void BindProfile(SqliteCommand command, LaunchProfileRecord profile)
    {
        command.Parameters.AddWithValue("$id", profile.Id.ToString("D"));
        command.Parameters.AddWithValue("$name", profile.Name);
        command.Parameters.AddWithValue("$kind", (int)profile.Kind);
        command.Parameters.AddWithValue("$arguments", profile.Arguments ?? "");
        command.Parameters.AddWithValue("$exe", (object?)profile.ExecutablePath ?? DBNull.Value);
        command.Parameters.AddWithValue("$work", (object?)profile.WorkingDirectory ?? DBNull.Value);
        command.Parameters.AddWithValue("$isDefault", profile.IsDefault ? 1 : 0);
        command.Parameters.AddWithValue("$preLaunch", string.IsNullOrWhiteSpace(profile.PreLaunchCommand) ? DBNull.Value : profile.PreLaunchCommand);
        command.Parameters.AddWithValue("$postExit", string.IsNullOrWhiteSpace(profile.PostExitCommand) ? DBNull.Value : profile.PostExitCommand);
    }

    private static GameRecord ReadGame(SqliteDataReader reader)
    {
        return new GameRecord
        {
            Id = Guid.Parse(reader.GetString(reader.GetOrdinal("id"))),
            Title = reader.GetString(reader.GetOrdinal("title")),
            Platform = (GamePlatform)reader.GetInt32(reader.GetOrdinal("platform")),
            Genre = (Genre)reader.GetInt32(reader.GetOrdinal("genre")),
            InstallPath = reader.GetString(reader.GetOrdinal("install_path")),
            ExecutablePath = OptionalString(reader, "executable_path"),
            WorkingDirectory = OptionalString(reader, "working_directory"),
            PlatformAppId = OptionalString(reader, "platform_app_id"),
            CoverPath = OptionalString(reader, "cover_path"),
            HeroPath = OptionalString(reader, "hero_path"),
            LogoPath = OptionalString(reader, "logo_path"),
            AddedAt = DateTimeOffset.Parse(reader.GetString(reader.GetOrdinal("added_at"))),
            LastPlayedAt = OptionalString(reader, "last_played_at") is string played ? DateTimeOffset.Parse(played) : null,
            PlayTimeSeconds = reader.GetInt64(reader.GetOrdinal("play_time_seconds")),
            IsFavorite = reader.GetInt32(reader.GetOrdinal("is_favorite")) != 0,
            SortOrder = reader.GetInt32(reader.GetOrdinal("sort_order")),
            Folder = OptionalString(reader, "folder"),
            Summary = OptionalString(reader, "summary"),
            IsHidden = reader.GetInt32(reader.GetOrdinal("is_hidden")) != 0,
            PlayStatus = (PlayStatus)reader.GetInt32(reader.GetOrdinal("play_status")),
            ProgressNote = OptionalString(reader, "progress_note"),
            Tags = ParseTags(OptionalString(reader, "tags")),
            SavePath = OptionalString(reader, "save_path"),
            AutoBackupSaves = reader.GetInt32(reader.GetOrdinal("auto_backup_saves")) != 0,
            MetadataLocked = reader.GetInt32(reader.GetOrdinal("metadata_locked")) != 0,
            BgmPath = OptionalString(reader, "bgm_path"),
            ScreenshotsPath = OptionalString(reader, "screenshots_path"),
            DiskSizeBytes = reader.GetInt64(reader.GetOrdinal("disk_size_bytes")),
            DiskSizeUpdatedAt = OptionalString(reader, "disk_size_updated_at") is string diskAt ? DateTimeOffset.Parse(diskAt) : null,
            Developer = OptionalString(reader, "developer"),
            ReleaseYear = OptionalInt(reader, "release_year"),
            IgdbId = OptionalString(reader, "igdb_id"),
            SteamGridId = OptionalString(reader, "steamgrid_id"),
        };
    }

    private static LaunchProfileRecord ReadProfile(SqliteDataReader reader)
    {
        return new LaunchProfileRecord
        {
            Id = Guid.Parse(reader.GetString(reader.GetOrdinal("id"))),
            GameId = Guid.Parse(reader.GetString(reader.GetOrdinal("game_id"))),
            Name = reader.GetString(reader.GetOrdinal("name")),
            Kind = (LaunchKind)reader.GetInt32(reader.GetOrdinal("kind")),
            Arguments = reader.GetString(reader.GetOrdinal("arguments")),
            ExecutablePath = OptionalString(reader, "executable_path"),
            WorkingDirectory = OptionalString(reader, "working_directory"),
            IsDefault = reader.GetInt32(reader.GetOrdinal("is_default")) != 0,
            PreLaunchCommand = OptionalString(reader, "pre_launch_command"),
            PostExitCommand = OptionalString(reader, "post_exit_command"),
        };
    }

    // One PRAGMA table_info per table instead of one per column: this runs on
    // every startup, when SQLite and the schema pages may still be cold.
    private static void EnsureColumns(SqliteConnection connection, string table, params (string Column, string Type)[] columns)
    {
        var existing = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        using (var info = connection.CreateCommand())
        {
            info.CommandText = $"PRAGMA table_info({table})";
            using var reader = info.ExecuteReader();
            while (reader.Read())
                existing.Add(reader.GetString(1));
        }

        foreach (var (column, type) in columns)
        {
            if (existing.Contains(column))
                continue;
            using var alter = connection.CreateCommand();
            alter.CommandText = $"ALTER TABLE {table} ADD COLUMN {column} {type}";
            alter.ExecuteNonQuery();
        }
    }

    private static string? OptionalString(SqliteDataReader reader, string name)
    {
        var ordinal = reader.GetOrdinal(name);
        return reader.IsDBNull(ordinal) ? null : reader.GetString(ordinal);
    }

    private static int? OptionalInt(SqliteDataReader reader, string name)
    {
        var ordinal = reader.GetOrdinal(name);
        return reader.IsDBNull(ordinal) ? null : reader.GetInt32(ordinal);
    }

    private static List<string> ParseTags(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return [];
        try
        {
            return JsonSerializer.Deserialize<List<string>>(raw) ?? [];
        }
        catch (JsonException)
        {
            return [];
        }
    }
}
