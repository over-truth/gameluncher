using GameLauncher.Core.Data;
using GameLauncher.Core.Launching;
using GameLauncher.Core.Metadata;
using GameLauncher.Core.Saves;
using GameLauncher.Core.Scanning;
using GameLauncher.Theming;
using Microsoft.UI.Xaml;

namespace GameLauncher;

public partial class App : Application
{
    public static Window Window { get; private set; } = null!;
    public static LibraryRepository Library { get; private set; } = null!;
    public static ScanService Scanner { get; private set; } = null!;
    public static LaunchService Launcher { get; private set; } = null!;
    public static SteamMetadataClient Metadata { get; private set; } = null!;
    public static SaveBackupService Saves { get; private set; } = null!;
    public static AmbientMusicService Music { get; private set; } = null!;
    public static ThemeService Theme { get; private set; } = null!;

    public App()
    {
        if (!SingleInstance.Claim())
            Environment.Exit(0);

        UnhandledException += (_, args) => WriteCrash(args.Exception);
        InitializeComponent();

        var root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "GameLauncher");
        Directory.CreateDirectory(root);
        // Theme applies before the first window so the persisted skin never flashes the default gold.
        Theme = new ThemeService(root);
        Library = new LibraryRepository(Path.Combine(root, "library.db"));
        Library.Initialize();
        // Repair runs deferred after the first frame (see MainWindow): it
        // re-reads the whole library a few times and can read every Steam
        // manifest, which is exactly the cold-start cost we must not block on.
        Scanner = new ScanService();
        Launcher = new LaunchService(Library);
        Metadata = new SteamMetadataClient(Path.Combine(root, "covers"));
        Metadata.ConfigureExternal(
            Theme.Settings.SteamGridDbApiKey,
            Theme.Settings.IgdbClientId,
            Theme.Settings.IgdbClientSecret);
        Saves = new SaveBackupService(Path.Combine(root, "save-backups"));
        Music = new AmbientMusicService(Path.Combine(root, "music"));
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        // First theme application must wait until here: touching
        // Application.Current.Resources inside the App constructor crashes WinUI.
        Theme.Initialize();
        var window = new MainWindow();
        Window = window;
        window.Activate();
        SingleInstance.Listen(() => window.DispatcherQueue.TryEnqueue(window.Summon));
    }

    public static void WriteCrash(Exception exception)
    {
        try
        {
            var root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "GameLauncher");
            Directory.CreateDirectory(root);
            File.WriteAllText(Path.Combine(root, "crash.log"), exception.ToString());
        }
        catch (IOException)
        {
        }
    }
}
