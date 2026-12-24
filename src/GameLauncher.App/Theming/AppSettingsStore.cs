using System.Text.Json;

namespace GameLauncher.Theming;

/// <summary>Reads/writes settings.json next to library.db. Any corruption falls back to defaults.</summary>
public sealed class AppSettingsStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
    };

    private readonly string _settingsPath;
    private readonly object _gate = new();

    public AppSettingsStore(string rootDirectory)
    {
        RootDirectory = rootDirectory;
        Directory.CreateDirectory(rootDirectory);
        _settingsPath = Path.Combine(rootDirectory, "settings.json");
    }

    public string RootDirectory { get; }

    public ThemeSettings Load()
    {
        try
        {
            if (File.Exists(_settingsPath))
            {
                var json = File.ReadAllText(_settingsPath);
                if (JsonSerializer.Deserialize<ThemeSettings>(json, JsonOptions) is { } settings)
                    return settings;
            }
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            // A broken settings file must never stop the launcher from starting.
        }

        return new ThemeSettings();
    }

    public string Serialize(ThemeSettings settings)
    {
        lock (_gate)
            return JsonSerializer.Serialize(settings, JsonOptions);
    }

    public void WriteJson(string json)
    {
        lock (_gate)
        {
            var temp = _settingsPath + ".tmp";
            File.WriteAllText(temp, json);
            File.Move(temp, _settingsPath, overwrite: true);
        }
    }

    public void Save(ThemeSettings settings) => WriteJson(Serialize(settings));
}
