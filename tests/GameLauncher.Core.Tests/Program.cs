using GameLauncher.Core.Data;
using GameLauncher.Core.Launching;
using GameLauncher.Core.Metadata;
using GameLauncher.Core.Models;
using GameLauncher.Core.Scanning;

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
Check(GenreMapper.FromLabels(["Action", "First-Person Shooter"]) == Genre.Fps, "fps wins over action");
Check(GenreMapper.FromLabels(["动作角色扮演", "动作"]) == Genre.Arpg, "arpg wins over action");
Check(GenreMapper.FromLabels(["角色扮演"]) == Genre.Rpg, "rpg");
Check(GenreMapper.FromLabels(["策略"]) == Genre.Strategy, "strategy");
Check(GenreMapper.FromLabels(["模拟"]) == Genre.ManagementSim, "simulation maps to management");
Check(GenreMapper.FromLabels(["战棋"]) == Genre.Tactics, "tactics");
Check(GenreMapper.FromLabels(["模拟养成"]) == Genre.LifeSim, "life sim");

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
    }, Genre.Rpg);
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
    Check(stored.Platform == GamePlatform.Steam && stored.PlatformAppId == "55" && stored.Genre == Genre.Rpg, "upgrade keeps genre and fills app id");
    Check(stored.Profiles.Count(profile => profile.IsDefault) == 1, "stored profile has one default");
    repository.UpdateGenre(stored.Id, Genre.Fps);
    repository.UpdateTitle(stored.Id, "Sky Quest");
    repository.UpdateFolder(stored.Id, "角色扮演");
    var named = repository.Get(stored.Id)!;
    Check(named.Title == "Sky Quest" && named.Folder == "角色扮演", "rename and folder");
    repository.UpdateFolder(stored.Id, null);
    Check(repository.Get(stored.Id)!.Folder is null, "folder cleared");
    repository.MarkLaunched(stored.Id);
    repository.AddPlayTime(stored.Id, 40);
    var played = repository.Get(stored.Id)!;
    Check(played.Genre == Genre.Fps && played.LastPlayedAt is not null && played.PlayTimeSeconds == 40, "genre and play time");
    var profile = played.Profiles[0];
    profile.Arguments = "-windowed";
    profile.Name = "窗口";
    repository.UpdateProfile(profile);
    Check(repository.Get(stored.Id)!.Profiles.Single(item => item.Id == profile.Id).Arguments == "-windowed", "profile update");
    repository.AddRoot(root);
    Check(repository.ListRoots().Count == 1, "scan root saved");
    repository.DeleteGame(stored.Id);
    Check(repository.ListGames().Count == 0, "delete game");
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

Console.WriteLine(failed == 0 ? "all checks passed" : $"{failed} failed");
return failed == 0 ? 0 : 1;

static void WriteExe(string path, int bytes)
{
    using var stream = File.Create(path);
    stream.SetLength(bytes);
}
