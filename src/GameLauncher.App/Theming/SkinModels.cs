using System.Text.Json.Serialization;

namespace GameLauncher.Theming;

public enum AccentMode
{
    Skin,
    FollowGame,
    Custom,
}

/// <summary>
/// One skin: a set of core tokens ("Bg", "Panel", "Accent", …) as #AARRGGBB hex.
/// Everything else (hover/pressed shades, alpha variants, heatmap steps) is
/// derived by <see cref="ThemeService"/>. Missing tokens fall back to the
/// default gold skin, so packs only need to carry what they override.
/// </summary>
public sealed class SkinDefinition
{
    public string Id { get; init; } = "";
    public string Name { get; init; } = "";
    public bool IsLight { get; init; }
    public bool IsBuiltIn { get; init; }

    /// <summary>Core tokens only; derived tokens are computed, never stored.</summary>
    public Dictionary<string, string> Tokens { get; init; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Absolute path for imported skins that carry a wallpaper; null for built-ins.</summary>
    public string? WallpaperPath { get; init; }

    // ---- Character beyond color (the "personality" of the skin) ----

    /// <summary>Background motif: none, dust, grid, waves, petals, stars, grain.</summary>
    public string Motif { get; set; } = "none";

    /// <summary>Navigation rail presentation: flush (full-height bar) or floating (glass card).</summary>
    public string Rail { get; set; } = "flush";

    /// <summary>Ambient glow shape in the hall: halo, wide, or lower.</summary>
    public string Glow { get; set; } = "halo";

    public double RadiusButton { get; set; } = 8;
    public double RadiusCard { get; set; } = 12;
    public double RadiusPanel { get; set; } = 12;

    /// <summary>Hover motion multiplier for cover cards (0.85 restrained .. 1.25 playful).</summary>
    public double Motion { get; set; } = 1.0;

    /// <summary>Short flavor line shown on the skin card, e.g. "浮岛导航 · 圆润舒缓".</summary>
    public string Tagline { get; set; } = "";

    public string TokenHex(string token, string fallback) =>
        Tokens.TryGetValue(token, out var hex) && ColorUtil.ParseHex(hex) is not null ? hex : fallback;
}

/// <summary>Persisted shape of an imported skin inside settings.json.</summary>
public sealed class ImportedSkinRecord
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public bool IsLight { get; set; }
    public Dictionary<string, string> Tokens { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public string? WallpaperPath { get; set; }
    public string Motif { get; set; } = "none";
    public string Rail { get; set; } = "flush";
    public string Glow { get; set; } = "halo";
    public double RadiusButton { get; set; } = 8;
    public double RadiusCard { get; set; } = 12;
    public double RadiusPanel { get; set; } = 12;
    public double Motion { get; set; } = 1.0;
    public string Tagline { get; set; } = "";

    public SkinDefinition ToDefinition() => new()
    {
        Id = Id,
        Name = Name,
        IsLight = IsLight,
        IsBuiltIn = false,
        Tokens = new Dictionary<string, string>(Tokens, StringComparer.OrdinalIgnoreCase),
        WallpaperPath = WallpaperPath,
        Motif = Motif,
        Rail = Rail,
        Glow = Glow,
        RadiusButton = RadiusButton,
        RadiusCard = RadiusCard,
        RadiusPanel = RadiusPanel,
        Motion = Motion,
        Tagline = Tagline,
    };
}

/// <summary>The user's live appearance choices, stored in settings.json.</summary>
public sealed class ThemeSettings
{
    public string SkinId { get; set; } = ThemeService.DefaultSkinId;
    public string AccentMode { get; set; } = nameof(Theming.AccentMode.Skin);
    public string CustomAccentHex { get; set; } = "#FFE7B15A";
    public string? WallpaperPath { get; set; }

    /// <summary>Opacity of the skin-colored veil over the wallpaper, 0..0.95.</summary>
    public double WallpaperDim { get; set; } = 0.72;

    /// <summary>Multiplier for the per-game ambient glow, 0..1.5.</summary>
    public double GlowIntensity { get; set; } = 1.0;

    /// <summary>Opacity of the skin's background motif layer, 0..1.</summary>
    public double PatternIntensity { get; set; } = 0.6;

    public List<ImportedSkinRecord> ImportedSkins { get; set; } = [];

    /// <summary>Optional SteamGridDB API key (free account). Empty disables that provider.</summary>
    public string SteamGridDbApiKey { get; set; } = "";

    /// <summary>Optional IGDB (Twitch) OAuth client id. Empty disables IGDB.</summary>
    public string IgdbClientId { get; set; } = "";

    /// <summary>Optional IGDB (Twitch) OAuth client secret. Stored only in local settings.json.</summary>
    public string IgdbClientSecret { get; set; } = "";

    [JsonIgnore]
    public Theming.AccentMode Mode =>
        Enum.TryParse<Theming.AccentMode>(AccentMode, ignoreCase: true, out var mode)
            ? mode
            : Theming.AccentMode.Skin;
}

/// <summary>skin.json inside a shareable .zip skin pack (or a standalone .json).</summary>
public sealed class SkinPackManifest
{
    public int SchemaVersion { get; set; } = 1;
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public bool IsLight { get; set; }
    public Dictionary<string, string> Tokens { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>File name of the wallpaper entry inside the same zip, if any.</summary>
    public string? Wallpaper { get; set; }

    // Optional character fields; missing/invalid values fall back to defaults on import.
    public string? Motif { get; set; }
    public string? Rail { get; set; }
    public string? Glow { get; set; }
    public double? RadiusButton { get; set; }
    public double? RadiusCard { get; set; }
    public double? RadiusPanel { get; set; }
    public double? Motion { get; set; }
    public string? Tagline { get; set; }
}
