using GameLauncher.Core.Data;
using Microsoft.Data.Sqlite;
using GameLauncher.Core.Launching;
using GameLauncher.Core.Metadata;
using GameLauncher.Core.Models;
using GameLauncher.Core.Saves;
using GameLauncher.Core.Scanning;
using GameLauncher.Core.Search;
using GameLauncher.Core.Stats;

int failed = 0;

void Check(bool condition, string name)
{
    if (condition)
    {
        Console.WriteLine($"ok   {name}");
        return;
    }

    failed++;
    Console.WriteLine($"FAIL {name}");
}

var libraryFolders = """
    "libraryfolders"
    {
        "0"
        {
            "path" "C:\\Program Files (x86)\\Steam"
        }
        "1" "D:\\SteamLibrary"
    }
    """;
var vdf = VdfParser.Parse(libraryFolders);
var folders = vdf.Child("libraryfolders");
Check(folders?.Child("0")?.Get("path") == @"C:\Program Files (x86)\Steam", "vdf nested path unescapes");
Check(folders?.Child("1")?.Value == @"D:\SteamLibrary", "vdf old library format");

var manifest = """
    // comment
    "AppState"
    {
        "appid" "730"
        "name" "Say \"hi\""
        "StateFlags" "4"
    }
    """;
var state = VdfParser.Parse(manifest).Child("AppState");
Check(state?.Get("appid") == "730" && state.Get("name") == "Say \"hi\"", "vdf comment and escape");

Check(GenreMapper.FromLabels(["Action", "Indie"]) == Genre.Action, "indie is not a genre");
Check(GenreMapper.FromLabels(["Action", "First-Person Shooter"]) == Genre.Shooter, "fps wins over action");
Check(GenreMapper.FromLabels(["动作角色扮演", "动作"]) == Genre.RolePlaying, "action rpg stays role-playing");
Check(GenreMapper.FromLabels(["角色扮演"]) == Genre.RolePlaying, "rpg");
Check(GenreMapper.FromLabels(["策略"]) == Genre.Strategy, "strategy");
Check(GenreMapper.FromLabels(["模拟"]) == Genre.Simulation, "simulation");
Check(GenreMapper.FromLabels(["战棋"]) == Genre.Strategy, "tactics folds into strategy");
Check(GenreMapper.FromLabels(["模拟养成"]) == Genre.Simulation, "life sim folds into simulation");
Check(GenreMapper.FromLabels(["Card Game", "Strategy"]) == Genre.Casual, "card wins over strategy");
Check(GenreMapper.FromLabels(["Racing"]) == Genre.Sports, "racing folds into sports");
Check(GenreMapper.FromLabels(["Horror", "Adventure"]) == Genre.Survival, "horror folds into survival");
Check(GenreMapper.FromLabels(["MOBA"]) == Genre.Strategy, "moba folds into strategy");
Check(Enum.GetValues<Genre>().Length == 10, "ten genres");

(string Title, Genre Genre)[] titled =
[
    ("9DM Far Cry 4", Genre.Shooter),
    ("9DM Far Cry 5", Genre.Shooter),
    ("9DM Super Seducer 3", Genre.Simulation),
    ("Arise", Genre.RolePlaying),
    ("BlackDesert", Genre.RolePlaying),
    ("Bloody Spell", Genre.Action),
    ("Expedition 33", Genre.RolePlaying),
    ("FIFA 23", Genre.Sports),
    ("Fallen Doll", Genre.Simulation),
    ("Fallen Doll Operation Lovecraft", Genre.Simulation),
    ("ForzaHorizon5", Genre.Sports),
    ("GTAV", Genre.Action),
    ("MilkMan", Genre.Simulation),
    ("Mirror", Genre.Casual),
    ("Noobs Want to Live", Genre.Survival),
    ("One Piece Pirate Warriors 4", Genre.Action),
    ("Paralogue", Genre.Simulation),
    ("Romance of the Three Kingdoms 13", Genre.Strategy),
    ("SecondExtinction", Genre.Shooter),
    ("Sekiro", Genre.Action),
    ("SkyrimSE", Genre.RolePlaying),
    ("Super Seducer CHS 2 0", Genre.Simulation),
    ("The Witcher 3 - Wild Hunt", Genre.RolePlaying),
    ("ThornSin v0 4 5", Genre.Action),
    ("地下城与勇士：创新世纪", Genre.Action),
    ("穿越火线", Genre.Shooter),
    ("纳迪亚之宝", Genre.Adventure),
    ("英雄联盟", Genre.Strategy),
];
foreach (var (title, genre) in titled)
    Check(GenreMapper.FromTitle(title) == genre, $"title {title}");
Check(GenreMapper.FromLegacy(14) == Genre.Casual, "legacy card");
Check(GenreMapper.FromLegacy(8) == Genre.Simulation, "legacy management");
Check(GenreMapper.FromLegacy(1) == Genre.Shooter, "legacy fps");

Check(PlatformLaunch.SteamArguments("730", null) == "-applaunch 730", "steam args");
Check(PlatformLaunch.SteamArguments("730", " -windowed ") == "-applaunch 730 -windowed", "steam extra args");
Check(
    PlatformLaunch.EpicUri("ns:item:app") == "com.epicgames.launcher://apps/ns%3Aitem%3Aapp?action=launch&silent=true",
    "epic uri");
Check(PlatformLaunch.EpicUri("only-one") is null, "epic uri rejects incomplete id");

var steamProfiles = LaunchProfileFactory.Create(Guid.NewGuid(), new DetectedGame
{
    Title = "Counter-Strike",
    Platform = GamePlatform.Steam,
    InstallPath = @"D:\Games\CS",
    PlatformAppId = "730",
    ExecutablePath = @"D:\Games\CS\cs.exe",
});
Check(steamProfiles.Single(profile => profile.IsDefault).Kind == LaunchKind.Platform, "steam defaults to platform");
Check(steamProfiles.Count(profile => profile.IsDefault) == 1, "one default profile");

var gogProfiles = LaunchProfileFactory.Create(Guid.NewGuid(), new DetectedGame
{
    Title = "Witcher",
    Platform = GamePlatform.Gog,
    InstallPath = @"D:\GOG\Witcher",
    PlatformAppId = "1207",
    ExecutablePath = @"D:\GOG\Witcher\witcher.exe",
    Arguments = "-nointro",
});
Check(gogProfiles.Single(profile => profile.IsDefault).Kind == LaunchKind.Executable, "gog defaults to exe");

var root = Path.Combine(Path.GetTempPath(), "gamelauncher-tests-" + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(root);
try
{
    var matched = Path.Combine(root, "SkyQuest");
    Directory.CreateDirectory(matched);
    Directory.CreateDirectory(Path.Combine(matched, "SkyQuest_Data"));
    WriteExe(Path.Combine(matched, "SkyQuest.exe"), 250_000);
    var found = GameFolderInspector.Inspect(matched);
    Check(found?.Confidence == DetectionConfidence.High && found.Platform == GamePlatform.Standalone, "unity-style game");

    var bare = Path.Combine(root, "nodejs");
    Directory.CreateDirectory(bare);
    Directory.CreateDirectory(Path.Combine(bare, "nodejs_Data"));
    WriteExe(Path.Combine(bare, "nodejs.exe"), 250_000);
    Check(GameFolderInspector.Inspect(bare) is null, "tool exe is ignored");

    var noise = Path.Combine(root, "Tools");
    Directory.CreateDirectory(noise);
    WriteExe(Path.Combine(noise, "unins000.exe"), 250_000);
    Check(GameFolderInspector.Inspect(noise) is null, "uninstaller is ignored");

    var nested = Path.Combine(root, "CoolGame", "bin");
    Directory.CreateDirectory(nested);
    Directory.CreateDirectory(Path.Combine(root, "CoolGame", "CoolGame_Data"));
    WriteExe(Path.Combine(nested, "CoolGame.exe"), 250_000);
    var nestedHit = GameFolderInspector.Inspect(Path.Combine(root, "CoolGame"));
    Check(
        nestedHit is not null && PathNormalizer.Normalize(nestedHit.InstallPath) == PathNormalizer.Normalize(Path.Combine(root, "CoolGame")),
        "bin folder belongs to the game root");

    var steam = Path.Combine(root, "HalfLife");
    Directory.CreateDirectory(steam);
    File.WriteAllText(Path.Combine(steam, "steam_appid.txt"), "220\n");
    var steamHit = GameFolderInspector.Inspect(steam);
    Check(steamHit?.Platform == GamePlatform.Steam && steamHit.PlatformAppId == "220", "steam_appid.txt");

    var gog = Path.Combine(root, "OldGame");
    Directory.CreateDirectory(gog);
    File.WriteAllText(Path.Combine(gog, "goggame-99.info"), """
        {"gameId":"99","name":"Old Game","playTasks":[{"category":"game","isPrimary":true,"path":"OldGame.exe","arguments":"-window"}]}
        """);
    WriteExe(Path.Combine(gog, "OldGame.exe"), 250_000);
    var gogHit = GogCatalog.ReadInfoFile(Path.Combine(gog, "goggame-99.info"));
    Check(gogHit?.Title == "Old Game" && gogHit.Arguments == "-window" && gogHit.ExecutablePath?.EndsWith("OldGame.exe") == true, "gog info");

    var xbox = Path.Combine(root, "XboxTitle");
    Directory.CreateDirectory(xbox);
    File.WriteAllText(Path.Combine(xbox, "MicrosoftGame.config"), """
        <Game configVersion="1">
          <Identity Name="Studio.XboxTitle" />
          <ExecutableList>
            <Executable Name="XboxTitle.exe" Id="Game" />
          </ExecutableList>
          <ShellVisuals DefaultDisplayName="Xbox Title" />
        </Game>
        """);
    WriteExe(Path.Combine(xbox, "XboxTitle.exe"), 250_000);
    var xboxHit = XboxCatalog.ReadConfig(Path.Combine(xbox, "MicrosoftGame.config"));
    Check(xboxHit?.Title == "Xbox Title" && xboxHit.ExecutablePath?.EndsWith("XboxTitle.exe") == true, "xbox config");

    var batch = await new ScanService().ScanFoldersAsync([root]);
    var titles = batch.Games.Select(game => game.Title).ToHashSet(StringComparer.OrdinalIgnoreCase);
    var steamApps = Path.Combine(root, "Steam", "steamapps");
    var installed = Path.Combine(steamApps, "common", "SkyQuest");
    Directory.CreateDirectory(installed);
    File.WriteAllText(Path.Combine(steamApps, "appmanifest_10.acf"), """
        "AppState"
        {
            "appid" "10"
            "installdir" "SkyQuest"
        }
        """);
    Check(SteamCatalog.FindAppId(installed) == "10", "steam install dir");

    Check(titles.Contains("SkyQuest") && titles.Contains("CoolGame") && titles.Contains("HalfLife"), "folder scan keeps games");
    Check(!titles.Contains("nodejs"), "folder scan skips tools");
    Check(!titles.Contains("Tools") && !batch.Games.Any(game => game.InstallPath.Contains($"{Path.DirectorySeparatorChar}bin", StringComparison.OrdinalIgnoreCase)), "folder scan drops junk");

    var merged = DetectionMerger.Merge(
    [
        new DetectedGame { Title = "SkyQuest", Platform = GamePlatform.Standalone, InstallPath = matched, Confidence = DetectionConfidence.Low },
        new DetectedGame { Title = "Sky Quest", Platform = GamePlatform.Steam, InstallPath = matched, PlatformAppId = "1", Confidence = DetectionConfidence.High },
    ]);
    Check(merged.Count == 1 && merged[0].Platform == GamePlatform.Steam && merged[0].PlatformAppId == "1", "merge prefers platform id");

    var db = Path.Combine(root, "library.db");
    var repository = new LibraryRepository(db);
    repository.Initialize();
    var added = repository.AddOrUpgrade(new DetectedGame
    {
        Title = "SkyQuest",
        Platform = GamePlatform.Standalone,
        InstallPath = matched,
        ExecutablePath = Path.Combine(matched, "SkyQuest.exe"),
        Confidence = DetectionConfidence.High,
    }, Genre.RolePlaying);
    var again = repository.AddOrUpgrade(new DetectedGame
    {
        Title = "SkyQuest",
        Platform = GamePlatform.Steam,
        InstallPath = matched,
        PlatformAppId = "55",
        Confidence = DetectionConfidence.High,
    });
    var stored = repository.ListGames().Single();
    Check(added == LibraryAddResult.Added && again == LibraryAddResult.Updated, "repository add then upgrade");
    Check(stored.Platform == GamePlatform.Steam && stored.PlatformAppId == "55" && stored.Genre == Genre.RolePlaying, "upgrade keeps genre and fills app id");
    Check(stored.Profiles.Count(profile => profile.IsDefault) == 1, "stored profile has one default");
    repository.UpdateGenre(stored.Id, Genre.Shooter);
    repository.UpdateTitle(stored.Id, "Sky Quest");
    repository.UpdateFolder(stored.Id, "角色扮演");
    var named = repository.Get(stored.Id)!;
    Check(named.Title == "Sky Quest" && named.Folder == "角色扮演", "rename and folder");
    repository.UpdateFolder(stored.Id, null);
    Check(repository.Get(stored.Id)!.Folder is null, "folder cleared");
    repository.UpdateHidden(stored.Id, true);
    Check(repository.Get(stored.Id)!.IsHidden, "hidden flag");
    repository.AddOrUpgrade(new DetectedGame
    {
        Title = "SkyQuest",
        Platform = GamePlatform.Steam,
        InstallPath = matched,
        PlatformAppId = "55",
        Confidence = DetectionConfidence.High,
    });
    Check(repository.Get(stored.Id)!.IsHidden, "upgrade keeps a hidden game hidden");
    repository.UpdateHidden(stored.Id, false);
    repository.UpdateSummary(stored.Id, "一句简介");
    repository.UpdateSortOrders([stored.Id]);
    var arranged = repository.Get(stored.Id)!;
    Check(arranged.Summary == "一句简介" && arranged.SortOrder == 0 && !arranged.IsHidden, "summary and custom order");
    Check(!InstallStatus.IsPresent(new GameRecord
    {
        Platform = GamePlatform.Standalone,
        InstallPath = Path.Combine(root, "missing-game"),
        ExecutablePath = Path.Combine(root, "missing-game", "gone.exe"),
    }), "standalone without exe is missing");
    Check(InstallStatus.IsPresent(new GameRecord
    {
        Platform = GamePlatform.Steam,
        PlatformAppId = "10",
        InstallPath = matched,
    }), "steam folder counts as installed");
    repository.MarkLaunched(stored.Id);
    var lastWeek = DateTimeOffset.Now.AddDays(-8);
    repository.RecordSession(stored.Id, lastWeek, 600);
    repository.RecordSession(stored.Id, DateTimeOffset.Now.AddMinutes(-50), 40);
    var played = repository.Get(stored.Id)!;
    Check(played.Genre == Genre.Shooter && played.LastPlayedAt is not null && played.PlayTimeSeconds == 640, "genre and play time");
    Check(repository.LastSession(stored.Id)?.Seconds == 40, "last session is the newest");
    Check(repository.SecondsSince(stored.Id, DateTimeOffset.Now.AddDays(-7)) == 40, "sessions since a date");
    Check(stored.Profiles.Count > 0 && repository.Get(stored.Id)!.DefaultProfile?.IsDefault == true, "default profile");
    var profile = played.Profiles[0];
    profile.Arguments = "-windowed";
    profile.Name = "窗口";
    repository.UpdateProfile(profile);
    Check(repository.Get(stored.Id)!.Profiles.Single(item => item.Id == profile.Id).Arguments == "-windowed", "profile update");
    var cmd = Path.Combine(Environment.SystemDirectory, "cmd.exe");
    var quick = new GameRecord { Id = Guid.NewGuid(), Title = "Quick", Platform = GamePlatform.Standalone, InstallPath = Path.Combine(root, "quick"), ExecutablePath = cmd };
    var waiting = await RunSession(repository, quick, "/c exit", async launcher =>
    {
        await Task.Delay(1500);
        Check(launcher.StateOf(quick.Id) == LaunchState.Starting, "launch keeps waiting after a launcher exits");
        launcher.StopWaiting(quick.Id);
    });
    Check(waiting.End.Result == SessionResult.Cancelled && waiting.States.SequenceEqual([LaunchState.Starting, LaunchState.Idle]), "waiting can be cancelled");
    var brief = await RunSession(repository, quick, "/c ping -n 10 127.0.0.1 >nul", null);
    Check(brief.States.SequenceEqual([LaunchState.Starting, LaunchState.Running, LaunchState.Idle]), "launch reports starting then running");
    Check(brief.End.Result == SessionResult.TooShort && repository.LastSession(quick.Id) is null, "short session is not recorded");

    repository.AddRoot(root);
    Check(repository.ListRoots().Count == 1, "scan root saved");
    repository.DeleteGame(stored.Id);
    Check(repository.ListGames().Count == 0, "delete game");

    var legacyPath = Path.Combine(root, "legacy.db");
    using (var connection = new SqliteConnection($"Data Source={legacyPath}"))
    {
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText =
            """
            CREATE TABLE games (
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
                folder TEXT
            );
            """;
        command.ExecuteNonQuery();
        InsertLegacy(connection, "Far Cry 4", 14, Path.Combine(root, "fc"));
        InsertLegacy(connection, "Cities", 8, Path.Combine(root, "cities"));
        InsertLegacy(connection, "Old Shooter", 1, Path.Combine(root, "shoot"));
    }

    var legacy = new LibraryRepository(legacyPath);
    legacy.Initialize();
    var migrated = legacy.ListGames().ToDictionary(game => game.Title);
    Check(migrated["Far Cry 4"].Genre == Genre.Shooter, "title reclass beats a stale card tag");
    Check(migrated["Cities"].Genre == Genre.Simulation, "legacy management becomes simulation");
    Check(migrated["Old Shooter"].Genre == Genre.Shooter, "legacy fps becomes shooter");
    legacy.Initialize();
    Check(legacy.ListGames().Single(game => game.Title == "Cities").Genre == Genre.Simulation, "migration does not run twice");
}
finally
{
    try
    {
        Directory.Delete(root, recursive: true);
    }
    catch (IOException)
    {
    }
}

Check(SteamCoverLookup.Key("9DM Far Cry 4") == "farcry4", "cover title drops 9dm");
Check(SteamCoverLookup.Key("Super Seducer CHS 2 0") == "superseducer2", "cover title reads version 2");
Check(SteamCoverLookup.Key("Romance of the Three Kingdoms XIII") == "romanceofthethreekingdoms13", "cover title folds roman numerals");
Check(SteamCoverLookup.DirectAppId("SkyrimSE", @"E:\GAME\SkyrimSE") == "489830", "skyrim cover id");
Check(SteamCoverLookup.DirectAppId("FIFA 23", @"G:\LocalGame\FIFA 23") == "1811260", "fifa cover id");
var seducer = SteamCoverLookup.Best("Super Seducer 2",
[
    ("938950", "Super Seducer 2 - Soundtrack", "app"),
    ("863570", "Super Seducer 2 - Advanced Seduction Tactics", "app"),
]);
Check(seducer?.AppId == "863570", "cover search skips soundtrack");
var kingdoms = SteamCoverLookup.Best("Romance of the Three Kingdoms 13",
[
    ("363150", "Romance of the Three Kingdoms XIII", "app"),
]);
Check(kingdoms?.AppId == "363150", "cover search matches reordered numerals");
var cry = SteamCoverLookup.Best("Far Cry 4",
[
    ("324343", "Far Cry 4 – Overrun", "app"),
    ("298110", "Far Cry 4", "app"),
    ("324340", "Far Cry 4 Season Pass", "app"),
]);
Check(cry?.AppId == "298110", "cover search prefers the base game");

// Phase 1 & 2 core tests: Pinyin search, play status, notes, tags, smart shelves, save backup, stats
Check(PinyinSearch.Initials("黑神话：悟空") == "hshwk", $"pinyin 黑神话悟空 ({PinyinSearch.Initials("黑神话：悟空")})");
Check(PinyinSearch.Initials("赛博朋克 2077") == "sbpk2077", $"pinyin 赛博朋克 ({PinyinSearch.Initials("赛博朋克 2077")})");
Check(PinyinSearch.Initials("艾尔登法环") == "aedfh", $"pinyin 艾尔登法环 ({PinyinSearch.Initials("艾尔登法环")})");
Check(PinyinSearch.Initials("只狼") == "zl", $"pinyin 只狼 ({PinyinSearch.Initials("只狼")})");
Check(PinyinSearch.Initials("英雄联盟") == "yxlm", $"pinyin 英雄联盟 ({PinyinSearch.Initials("英雄联盟")})");
Check(PinyinSearch.Initials("穿越火线") == "cyhx", $"pinyin 穿越火线 ({PinyinSearch.Initials("穿越火线")})");
Check(PinyinSearch.Initials("地下城与勇士") == "dxcyys", $"pinyin 地下城与勇士 ({PinyinSearch.Initials("地下城与勇士")})");
Check(PinyinSearch.Initials("原神") == "ys", $"pinyin 原神 ({PinyinSearch.Initials("原神")})");
Check(PinyinSearch.Initials("博德之门") == "bdzm", $"pinyin 博德之门 ({PinyinSearch.Initials("博德之门")})");
Check(PinyinSearch.Initials("Elden Ring") == "er", $"english initials ({PinyinSearch.Initials("Elden Ring")})");
Check(PinyinSearch.Matches("黑神话：悟空", "hsh"), "pinyin prefix match");
Check(PinyinSearch.Matches("黑神话：悟空", "wk"), "pinyin substring match");
Check(PinyinSearch.Matches("The Witcher 3", "w3"), "english subsequence match");
Check(!PinyinSearch.Matches("只狼", "xyz"), "pinyin non-match");

var phaseRoot = Path.Combine(Path.GetTempPath(), "gamelauncher-phase12-" + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(phaseRoot);
try
{
    var repo2 = new LibraryRepository(Path.Combine(phaseRoot, "lib.db"));
    repo2.Initialize();
    var gameDir = Path.Combine(phaseRoot, "BlackMyth");
    Directory.CreateDirectory(gameDir);
    repo2.AddOrUpgrade(new DetectedGame
    {
        Title = "黑神话：悟空",
        Platform = GamePlatform.Steam,
        InstallPath = gameDir,
        PlatformAppId = "2358720",
        Confidence = DetectionConfidence.High,
    }, Genre.Action);
    var g = repo2.ListGames().Single();

    repo2.UpdatePlayStatus(g.Id, PlayStatus.Playing);
    repo2.UpdateProgressNote(g.Id, "打完虎先锋，准备去黄风阵");
    repo2.UpdateTags(g.Id, ["魂系", "国产", "魂系"]);
    repo2.UpdateMetadataLock(g.Id, true);
    repo2.UpdateArtwork(g.Id, Genre.RolePlaying, "auto-cover.jpg", "auto-hero.jpg", true, true, "auto", "auto-logo.png", true, force: false);
    var lockedGame = repo2.Get(g.Id)!;
    Check(lockedGame.PlayStatus == PlayStatus.Playing, "play status persisted");
    Check(lockedGame.ProgressNote == "打完虎先锋，准备去黄风阵", "progress note persisted");
    Check(lockedGame.Tags.SequenceEqual(["魂系", "国产"]), "tags deduplicated and persisted");
    Check(lockedGame.MetadataLocked && lockedGame.CoverPath is null && lockedGame.LogoPath is null, "metadata lock blocks auto artwork");

    repo2.UpdateCustomArtwork(g.Id, coverPath: "custom-cover.png", logoPath: "custom-logo.png", setCover: true, setLogo: true);
    var customArt = repo2.Get(g.Id)!;
    Check(customArt.CoverPath == "custom-cover.png" && customArt.LogoPath == "custom-logo.png", "custom artwork persisted");

    var shelf = new SmartShelfRecord
    {
        Name = "国产魂系",
        Tag = "魂系",
        PlayStatus = PlayStatus.Playing,
    };
    repo2.SaveSmartShelf(shelf);
    var shelves = repo2.ListSmartShelves();
    Check(shelves.Count == 1 && shelves[0].Name == "国产魂系" && shelves[0].Tag == "魂系", "smart shelf saved");
    repo2.DeleteSmartShelf(shelf.Id);
    Check(repo2.ListSmartShelves().Count == 0, "smart shelf deleted");

    // Save backup time machine
    var saveDir = Path.Combine(phaseRoot, "saves");
    Directory.CreateDirectory(saveDir);
    var saveFile = Path.Combine(saveDir, "slot1.sav");
    File.WriteAllText(saveFile, "version-1");
    repo2.UpdateSaveConfig(g.Id, saveDir, autoBackup: true);
    var withSave = repo2.Get(g.Id)!;
    Check(withSave.SavePath == saveDir && withSave.AutoBackupSaves, "save config persisted");

    var backupSvc = new SaveBackupService(Path.Combine(phaseRoot, "backups"));
    var b1 = backupSvc.Backup(withSave, "打虎先锋前");
    File.WriteAllText(saveFile, "version-2-corrupted");
    backupSvc.Restore(withSave, b1.FilePath);
    Check(File.ReadAllText(saveFile) == "version-1", "save restore brings back v1");
    var allBackups = backupSvc.ListBackups(g.Id);
    Check(allBackups.Count == 2 && allBackups.Any(b => b.Note == "还原前安全快照"), "restore creates pre-restore safety snapshot");

    // Stats service
    var now = new DateTimeOffset(2026, 11, 26, 22, 0, 0, TimeSpan.FromHours(8));
    repo2.RecordSession(g.Id, now.AddDays(-2), 3600);
    repo2.RecordSession(g.Id, now.AddDays(-1), 5400);
    repo2.RecordSession(g.Id, now.AddHours(-1), 1800);
    var stats = StatsService.Compute(repo2, now, heatmapWeeks: 4);
    Check(stats.TotalSeconds == 10800 && stats.TotalSessions == 3, "stats total seconds and sessions");
    Check(stats.CurrentStreakDays == 3 && stats.LongestStreakDays == 3, "stats streak calculation");
    Check(stats.Heatmap.Count == 28 && stats.TopGames.Count == 1 && stats.RecentJourneys.Count == 3, "stats heatmap, top games, journeys");
}
finally
{
    try
    {
        Directory.Delete(phaseRoot, recursive: true);
    }
    catch (IOException)
    {
    }
}

Console.WriteLine(failed == 0 ? "all checks passed" : $"{failed} failed");
return failed == 0 ? 0 : 1;

static async Task<(LaunchActivity End, List<LaunchState> States)> RunSession(
    LibraryRepository repository,
    GameRecord game,
    string arguments,
    Func<LaunchService, Task>? during)
{
    var launcher = new LaunchService(repository);
    var states = new List<LaunchState>();
    var ended = new TaskCompletionSource<LaunchActivity>(TaskCreationOptions.RunContinuationsAsynchronously);
    launcher.ActivityChanged += (_, activity) =>
    {
        lock (states)
            states.Add(activity.State);
        if (activity.State == LaunchState.Idle)
            ended.TrySetResult(activity);
    };
    launcher.Launch(game, new LaunchProfileRecord { Id = Guid.NewGuid(), GameId = game.Id, Kind = LaunchKind.Executable, Arguments = arguments });
    if (during is not null)
        await during(launcher);
    var end = await ended.Task.WaitAsync(TimeSpan.FromSeconds(40));
    lock (states)
        return (end, states.ToList());
}

static void WriteExe(string path, int bytes)
{
    using var stream = File.Create(path);
    stream.SetLength(bytes);
}

static void InsertLegacy(SqliteConnection connection, string title, int genre, string path)
{
    using var insert = connection.CreateCommand();
    insert.CommandText =
        """
        INSERT INTO games (id, title, platform, genre, install_path, added_at)
        VALUES ($id, $title, 5, $genre, $path, $added)
        """;
    insert.Parameters.AddWithValue("$id", Guid.NewGuid().ToString("D"));
    insert.Parameters.AddWithValue("$title", title);
    insert.Parameters.AddWithValue("$genre", genre);
    insert.Parameters.AddWithValue("$path", path);
    insert.Parameters.AddWithValue("$added", DateTimeOffset.Now.ToString("O"));
    insert.ExecuteNonQuery();
}
