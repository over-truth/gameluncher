using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Windows.UI;

namespace GameLauncher.Theming;

/// <summary>
/// Owns the active skin. All chrome colors are semantic tokens held by shared
/// <see cref="SolidColorBrush"/> instances in App.xaml; applying a skin mutates
/// those instances in place so every already-rendered control updates without
/// a restart (replacing resource entries would not, because the XAML uses
/// StaticResource lookups).
/// </summary>
public sealed class ThemeService
{
    public const string DefaultSkinId = "default-gold";

    private static readonly string[] CoreTokens =
    [
        "Bg", "BgDeep", "Panel", "PanelElevated", "Ink", "Mute", "Faint",
        "Accent", "BorderSubtle", "BorderStrong",
    ];

    private static readonly Dictionary<string, string> DefaultTokens = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Bg"] = "#FF0B0D12",
        ["BgDeep"] = "#FF080A0F",
        ["Panel"] = "#FF141820",
        ["PanelElevated"] = "#FF181D27",
        ["Ink"] = "#FFF6F1E7",
        ["Mute"] = "#FFA7A094",
        ["Faint"] = "#FF7F848F",
        ["Accent"] = "#FFE7B15A",
        ["BorderSubtle"] = "#FF31343E",
        ["BorderStrong"] = "#FF3E434F",
    };

    private static readonly Dictionary<string, string> BrushKeys = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Ink"] = "InkBrush",
        ["Mute"] = "MuteBrush",
        ["Faint"] = "FaintBrush",
        ["Accent"] = "AccentBrush",
        ["AccentHover"] = "AccentHoverBrush",
        ["AccentPressed"] = "AccentPressedBrush",
        ["OnAccent"] = "OnAccentBrush",
        ["Bg"] = "BgBrush",
        ["BgDeep"] = "BgDeepBrush",
        ["Panel"] = "PanelBrush",
        ["PanelElevated"] = "PanelElevatedBrush",
        ["PanelOverlay"] = "PanelOverlayBrush",
        ["PanelAlpha"] = "PanelAlphaBrush",
        ["PanelHover"] = "PanelHoverBrush",
        ["NavRail"] = "NavRailBrush",
        ["BgAlpha"] = "BgAlphaBrush",
        ["CoverOverlay"] = "CoverOverlayBrush",
        ["CoverOverlayStrong"] = "CoverOverlayStrongBrush",
        ["BorderSubtle"] = "BorderSubtleBrush",
        ["BorderStrong"] = "BorderStrongBrush",
        ["Thumb"] = "ThumbBrush",
        ["Scrim"] = "ScrimBrush",
        ["OnCover"] = "OnCoverBrush",
        ["Heat0"] = "Heat0Brush",
        ["Heat1"] = "Heat1Brush",
        ["Heat2"] = "Heat2Brush",
        ["Heat3"] = "Heat3Brush",
        ["Heat4"] = "Heat4Brush",
    };

    public static ThemeService? Current { get; private set; }

    private readonly AppSettingsStore _store;
    private readonly Dictionary<string, Color> _colors = new(StringComparer.OrdinalIgnoreCase);
    private Color? _followAccent;
    private CancellationTokenSource? _saveCts;
    private string? _patternKey;

    public ThemeSettings Settings { get; }
    public string RootDirectory => _store.RootDirectory;
    public IReadOnlyList<SkinDefinition> BuiltinSkins { get; } = CreateBuiltins();
    public IReadOnlyList<SkinDefinition> AllSkins =>
        BuiltinSkins.Concat(Settings.ImportedSkins.Select(record => record.ToDefinition())).ToList();

    public SkinDefinition ActiveSkin =>
        AllSkins.FirstOrDefault(skin => skin.Id == Settings.SkinId) ?? BuiltinSkins[0];

    public bool IsLight => ActiveSkin.IsLight;
    public Color EffectiveAccent { get; private set; } = Color.FromArgb(255, 231, 177, 90);
    public AccentMode AccentMode => Settings.Mode;

    /// <summary>Raised on the UI thread after tokens have been re-applied.</summary>
    public event Action? Changed;

    public ThemeService(string rootDirectory)
    {
        _store = new AppSettingsStore(rootDirectory);
        Settings = _store.Load();
        Current = this;
        // NOTE: do not apply here. Application.Current.Resources is not safe to
        // touch from the App constructor in WinUI3 (native XAML crash); the
        // first ApplyTheme happens in App.OnLaunched via Initialize().
    }

    /// <summary>Applies the persisted skin. Call from OnLaunched before showing any window.</summary>
    public void Initialize() => ApplyTheme();

    // ---- Palette access for code-built UI ----

    public Color GetColor(string token) =>
        _colors.TryGetValue(token, out var color) ? color : Color.FromArgb(255, 231, 177, 90);

    public Brush GetBrush(string key) => (Brush)Application.Current.Resources[key];

    public Color HeatColor(int level) => GetColor($"Heat{Math.Clamp(level, 0, 4)}");

    /// <summary>Core token color of an arbitrary skin (for preview cards), with default-skin fallback.</summary>
    public Color ResolveSkinColor(SkinDefinition skin, string token)
    {
        var hex = DefaultTokens.TryGetValue(token, out var fallback)
            ? skin.TokenHex(token, fallback)
            : skin.Tokens.GetValueOrDefault(token);
        return ColorUtil.ParseHex(hex) ?? ColorUtil.ParseHex("#FFE7B15A")!.Value;
    }

    public static Brush BrushOf(string key) => (Brush)Application.Current.Resources[key];

    /// <summary>Fresh brush with the effective accent at the given alpha, for code-built chips/pills.</summary>
    public SolidColorBrush AccentAlphaBrush(byte alpha) =>
        new(ColorUtil.WithAlpha(EffectiveAccent, alpha));

    /// <summary>The shared accent brush instance; mutating it recolors everything bound to it.</summary>
    public SolidColorBrush AccentSurfaceBrush =>
        (SolidColorBrush)Application.Current.Resources["AccentBrush"];

    public static readonly SolidColorBrush TransparentBrush = new(Colors.Transparent);

    // ---- Mutations ----

    public void ApplySkin(string skinId)
    {
        Settings.SkinId = AllSkins.Any(skin => skin.Id == skinId) ? skinId : DefaultSkinId;
        ApplyTheme();
        SaveDebounced();
    }

    public void SetAccentMode(AccentMode mode)
    {
        Settings.AccentMode = mode.ToString();
        if (mode != AccentMode.FollowGame)
            _followAccent = null;
        ApplyTheme();
        SaveDebounced();
    }

    public void SetCustomAccent(Color color)
    {
        Settings.AccentMode = AccentMode.Custom.ToString();
        Settings.CustomAccentHex = ColorUtil.ToHex(ColorUtil.WithAlpha(color, 255));
        _followAccent = null;
        ApplyTheme();
        SaveDebounced();
    }

    /// <summary>Called by the library page when the highlighted game's hero accent changes.</summary>
    public void SetFollowAccent(Color? color)
    {
        if (_followAccent == color)
            return;
        _followAccent = color;
        if (Settings.Mode == AccentMode.FollowGame)
            ApplyTheme();
    }

    public void SetWallpaper(string? path)
    {
        Settings.WallpaperPath = !string.IsNullOrWhiteSpace(path) && File.Exists(path) ? path : null;
        ApplyTheme();
        SaveDebounced();
    }

    public void SetWallpaperDim(double dim)
    {
        Settings.WallpaperDim = Math.Clamp(dim, 0.0, 0.95);
        ApplyTheme();
        SaveDebounced();
    }

    public void SetGlowIntensity(double intensity)
    {
        Settings.GlowIntensity = Math.Clamp(intensity, 0.0, 1.5);
        ApplyTheme();
        SaveDebounced();
    }

    public void SetPatternIntensity(double intensity)
    {
        Settings.PatternIntensity = Math.Clamp(intensity, 0.0, 1.0);
        ApplyTheme();
        SaveDebounced();
    }

    public void ResetDefaults()
    {
        var imported = Settings.ImportedSkins;
        Settings.SkinId = DefaultSkinId;
        Settings.AccentMode = AccentMode.Skin.ToString();
        Settings.CustomAccentHex = DefaultTokens["Accent"];
        Settings.WallpaperPath = null;
        Settings.WallpaperDim = 0.72;
        Settings.GlowIntensity = 1.0;
        Settings.ImportedSkins = imported;
        _followAccent = null;
        ApplyTheme();
        SaveDebounced();
    }

    public void SaveNow()
    {
        try
        {
            _store.Save(Settings);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Persistence is best-effort; the live theme still applies.
        }
    }

    private void SaveDebounced()
    {
        _saveCts?.Cancel();
        _saveCts?.Dispose();
        var cts = new CancellationTokenSource();
        _saveCts = cts;
        var json = _store.Serialize(Settings);
        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(350, cts.Token).ConfigureAwait(false);
                _store.WriteJson(json);
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
            }
        });
    }

    // ---- Resolution ----

    private void ApplyTheme()
    {
        var skin = ActiveSkin;
        var core = new Dictionary<string, Color>(StringComparer.OrdinalIgnoreCase);
        foreach (var token in CoreTokens)
        {
            var hex = skin.TokenHex(token, DefaultTokens[token]);
            core[token] = ColorUtil.ParseHex(hex) ?? ColorUtil.ParseHex(DefaultTokens[token])!.Value;
        }

        var rawAccent = Settings.Mode switch
        {
            AccentMode.Custom => ColorUtil.ParseHex(Settings.CustomAccentHex) ?? core["Accent"],
            AccentMode.FollowGame when _followAccent is { } follow => follow,
            _ => core["Accent"],
        };
        // Built-in palettes are contrast-audited by hand; extracted, hand-picked,
        // and imported accents are luminance-normalized so text on (and in) the
        // accent stays legible instead of depending on the source image/picker.
        var accent = Settings.Mode == AccentMode.Skin && skin.IsBuiltIn
            ? rawAccent
            : ColorUtil.NormalizeAccent(rawAccent, IsLight);
        EffectiveAccent = accent;

        var bg = core["Bg"];
        var bgDeep = core["BgDeep"];
        var panel = core["Panel"];
        var panelElevated = core["PanelElevated"];
        var ink = core["Ink"];

        _colors.Clear();
        foreach (var (token, color) in core)
            _colors[token] = color;
        _colors["Accent"] = accent;
        _colors["AccentHover"] = ColorUtil.Shift(accent, IsLight ? 12 : 20);
        _colors["AccentPressed"] = ColorUtil.Shift(accent, -20);
        _colors["OnAccent"] = ColorUtil.OnAccentFor(accent);
        _colors["PanelHover"] = ColorUtil.Blend(panelElevated, ink, 0.14);
        _colors["Thumb"] = ColorUtil.Blend(panelElevated, ink, 0.09);
        _colors["NavRail"] = ColorUtil.WithAlpha(panel, 0xF0);
        _colors["PanelOverlay"] = ColorUtil.WithAlpha(panel, 0xFA);
        _colors["PanelAlpha"] = ColorUtil.WithAlpha(panel, 0xB3);
        _colors["BgAlpha"] = ColorUtil.WithAlpha(bg, 0xCC);
        _colors["CoverOverlay"] = ColorUtil.WithAlpha(bgDeep, 0xB3);
        _colors["CoverOverlayStrong"] = ColorUtil.WithAlpha(panel, 0xE6);
        _colors["Scrim"] = Color.FromArgb(0xCC, 7, 9, 13);
        _colors["OnCover"] = Color.FromArgb(255, 246, 241, 231);
        _colors["Heat0"] = panelElevated;
        _colors["Heat1"] = ColorUtil.Blend(panelElevated, accent, 0.25);
        _colors["Heat2"] = ColorUtil.Blend(panelElevated, accent, 0.5);
        _colors["Heat3"] = ColorUtil.Blend(panelElevated, accent, 0.75);
        _colors["Heat4"] = accent;

        var resources = Application.Current.Resources;
        foreach (var (token, brushKey) in BrushKeys)
        {
            var color = _colors[token];
            if (resources[brushKey] is SolidColorBrush brush)
                brush.Color = color;
            else
                resources[brushKey] = new SolidColorBrush(color);
        }

        // Color entries feed {ThemeResource} gradient stops, which do re-resolve.
        foreach (var token in CoreTokens.Concat(["AccentHover", "AccentPressed"]))
            resources[$"{token}Color"] = _colors[token];

        resources["ButtonRadius"] = new CornerRadius(skin.RadiusButton);
        resources["CardRadius"] = new CornerRadius(skin.RadiusCard);
        resources["PanelRadius"] = new CornerRadius(skin.RadiusPanel);

        UpdatePatternBrush(skin, accent, core["Ink"]);

        Changed?.Invoke();
    }

    /// <summary>Regenerates the motif texture only when skin/accent actually changed.</summary>
    private void UpdatePatternBrush(SkinDefinition skin, Color accent, Color ink)
    {
        if (Application.Current.Resources["PatternBrush"] is not ImageBrush brush)
            return;
        if (skin.Motif == "none")
        {
            brush.ImageSource = null;
            _patternKey = null;
            return;
        }

        var key = $"{skin.Id}|{skin.Motif}|{ColorUtil.ToHex(accent)}|{ColorUtil.ToHex(ink)}";
        if (key == _patternKey)
            return;
        _patternKey = key;
        _ = ApplyPatternAsync(brush, PatternGenerator.Generate(skin.Motif, accent, ink), key);
    }

    private async Task ApplyPatternAsync(ImageBrush brush, Windows.Graphics.Imaging.SoftwareBitmap bitmap, string key)
    {
        var source = new Microsoft.UI.Xaml.Media.Imaging.SoftwareBitmapSource();
        await source.SetBitmapAsync(bitmap);
        if (key == _patternKey)
            brush.ImageSource = source;
    }

    // ---- Skin packs (.zip / .json) ----

    public SkinDefinition ImportSkinPack(string sourcePath)
    {
        SkinPackManifest manifest;
        string? wallpaperEntry = null;
        ZipArchive? archive = null;

        try
        {
            if (Path.GetExtension(sourcePath).Equals(".zip", StringComparison.OrdinalIgnoreCase))
            {
                archive = ZipFile.OpenRead(sourcePath);
                var entry = archive.Entries.FirstOrDefault(e =>
                        string.Equals(Path.GetFileName(e.FullName), "skin.json", StringComparison.OrdinalIgnoreCase))
                    ?? archive.Entries.FirstOrDefault(e =>
                        e.FullName.EndsWith(".json", StringComparison.OrdinalIgnoreCase));
                if (entry is null)
                    throw new InvalidDataException("皮肤包里没有 skin.json。");
                manifest = ReadManifest(entry);
                wallpaperEntry = manifest.Wallpaper;
            }
            else
            {
                manifest = ReadManifest(File.ReadAllText(sourcePath));
            }

            if (manifest.SchemaVersion > 1)
                throw new InvalidDataException($"不支持的皮肤包版本：{manifest.SchemaVersion}。");

            var id = SanitizeId(manifest.Id);
            string? wallpaperPath = null;
            if (archive is not null && !string.IsNullOrWhiteSpace(wallpaperEntry))
            {
                var fileName = Path.GetFileName(wallpaperEntry);
                var entry = archive.Entries.FirstOrDefault(e =>
                    string.Equals(Path.GetFileName(e.FullName), fileName, StringComparison.OrdinalIgnoreCase));
                if (entry is not null && entry.Length <= 32 * 1024 * 1024)
                {
                    var extension = Path.GetExtension(fileName);
                    if (extension is ".png" or ".jpg" or ".jpeg" or ".webp")
                    {
                        var directory = Path.Combine(RootDirectory, "skins", id);
                        Directory.CreateDirectory(directory);
                        wallpaperPath = Path.Combine(directory, fileName);
                        using var input = entry.Open();
                        using var output = File.Create(wallpaperPath);
                        input.CopyTo(output);
                    }
                }
            }

            var manifestTokens = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var (key, value) in manifest.Tokens)
                manifestTokens[key] = value;

            var tokens = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var token in CoreTokens)
            {
                if (manifestTokens.TryGetValue(token, out var hex) && ColorUtil.ParseHex(hex) is { } color)
                    tokens[token] = ColorUtil.ToHex(color);
            }

            var record = new ImportedSkinRecord
            {
                Id = id,
                Name = string.IsNullOrWhiteSpace(manifest.Name) ? id : manifest.Name.Trim(),
                IsLight = manifest.IsLight,
                Tokens = tokens,
                WallpaperPath = wallpaperPath,
                Motif = manifest.Motif is { } motif && ValidMotifs.Contains(motif) ? motif : "none",
                Rail = manifest.Rail == "floating" ? "floating" : "flush",
                Glow = manifest.Glow is { } glow && ValidGlows.Contains(glow) ? glow : "halo",
                RadiusButton = ClampRadius(manifest.RadiusButton, 8),
                RadiusCard = ClampRadius(manifest.RadiusCard, 12),
                RadiusPanel = ClampRadius(manifest.RadiusPanel, 12),
                Motion = manifest.Motion is { } motion ? Math.Clamp(motion, 0.5, 1.6) : 1.0,
                Tagline = (manifest.Tagline ?? "").Trim(),
            };
            if (record.Tagline.Length > 40)
                record.Tagline = record.Tagline[..40];

            Settings.ImportedSkins.RemoveAll(existing => existing.Id == id);
            Settings.ImportedSkins.Add(record);
            if (wallpaperPath is not null)
                Settings.WallpaperPath = wallpaperPath;
            Settings.SkinId = id;
            SaveNow();
            ApplyTheme();
            return record.ToDefinition();
        }
        finally
        {
            archive?.Dispose();
        }
    }

    public void ExportSkinPack(string zipPath)
    {
        var skin = ActiveSkin;
        var tokens = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var token in CoreTokens)
        {
            var hex = token == "Accent" && Settings.Mode == AccentMode.Custom
                ? Settings.CustomAccentHex
                : skin.TokenHex(token, DefaultTokens[token]);
            tokens[token] = ColorUtil.ToHex(ColorUtil.ParseHex(hex)!.Value);
        }

        string? wallpaper = null;
        if (!string.IsNullOrWhiteSpace(Settings.WallpaperPath) && File.Exists(Settings.WallpaperPath))
            wallpaper = Path.GetFileName(Settings.WallpaperPath);

        var manifest = new SkinPackManifest
        {
            SchemaVersion = 1,
            Id = skin.Id,
            Name = skin.Name,
            IsLight = skin.IsLight,
            Tokens = tokens,
            Wallpaper = wallpaper,
            Motif = skin.Motif,
            Rail = skin.Rail,
            Glow = skin.Glow,
            RadiusButton = skin.RadiusButton,
            RadiusCard = skin.RadiusCard,
            RadiusPanel = skin.RadiusPanel,
            Motion = skin.Motion,
            Tagline = skin.Tagline,
        };

        using var stream = new FileStream(zipPath, FileMode.Create, FileAccess.Write);
        using var archive = new ZipArchive(stream, ZipArchiveMode.Create);
        var entry = archive.CreateEntry("skin.json");
        using (var writer = new StreamWriter(entry.Open(), Encoding.UTF8))
            writer.Write(JsonSerializer.Serialize(manifest, new JsonSerializerOptions { WriteIndented = true }));
        if (wallpaper is not null)
            archive.CreateEntryFromFile(Settings.WallpaperPath!, wallpaper);
    }

    private static SkinPackManifest ReadManifest(ZipArchiveEntry entry)
    {
        using var reader = new StreamReader(entry.Open(), Encoding.UTF8);
        return ReadManifest(reader.ReadToEnd());
    }

    private static SkinPackManifest ReadManifest(string json) =>
        JsonSerializer.Deserialize<SkinPackManifest>(json,
            new JsonSerializerOptions { PropertyNameCaseInsensitive = true })
        ?? throw new InvalidDataException("皮肤包清单无法解析。");

    private static string SanitizeId(string? raw)
    {
        var cleaned = Regex.Replace(raw ?? "", "[^a-zA-Z0-9_-]+", "-").Trim('-');
        return cleaned.Length > 0 ? cleaned : "skin-" + Guid.NewGuid().ToString("N")[..8];
    }

    private static readonly HashSet<string> ValidMotifs =
        new(StringComparer.OrdinalIgnoreCase) { "none", "dust", "grid", "waves", "petals", "stars", "grain" };

    private static readonly HashSet<string> ValidGlows =
        new(StringComparer.OrdinalIgnoreCase) { "halo", "wide", "lower" };

    private static double ClampRadius(double? value, double fallback) =>
        value is { } v ? Math.Clamp(v, 0.0, 28.0) : fallback;

    // ---- Built-ins ----

    private static SkinDefinition Skin(string id, string name, bool isLight, params (string Token, string Hex)[] tokens) =>
        new()
        {
            Id = id,
            Name = name,
            IsLight = isLight,
            IsBuiltIn = true,
            Tokens = tokens.ToDictionary(token => token.Token, token => token.Hex, StringComparer.OrdinalIgnoreCase),
        };

    private static IReadOnlyList<SkinDefinition> CreateBuiltins()
    {
        var gold = Skin(DefaultSkinId, "曜金", false,
            ("Bg", "#FF0B0D12"), ("BgDeep", "#FF080A0F"), ("Panel", "#FF141820"), ("PanelElevated", "#FF181D27"),
            ("Ink", "#FFF6F1E7"), ("Mute", "#FFA7A094"), ("Faint", "#FF7F848F"), ("Accent", "#FFE7B15A"),
            ("BorderSubtle", "#FF31343E"), ("BorderStrong", "#FF3E434F"));
        gold.Motif = "dust";
        gold.Tagline = "经典金边 · 细尘底纹";

        var midnight = Skin("midnight", "午夜蓝", false,
            ("Bg", "#FF090C13"), ("BgDeep", "#FF070A10"), ("Panel", "#FF121826"), ("PanelElevated", "#FF182136"),
            ("Ink", "#FFEAF0FA"), ("Mute", "#FF9AA7BD"), ("Faint", "#FF78859A"), ("Accent", "#FF6AA8FF"),
            ("BorderSubtle", "#FF2B3548"), ("BorderStrong", "#FF36435D"));
        midnight.Motif = "grid";
        midnight.Glow = "wide";
        midnight.RadiusButton = 6;
        midnight.RadiusCard = 8;
        midnight.RadiusPanel = 6;
        midnight.Motion = 0.85;
        midnight.Tagline = "利落切角 · 网格底纹";

        var jade = Skin("jade", "青玉", false,
            ("Bg", "#FF0A1210"), ("BgDeep", "#FF070D0B"), ("Panel", "#FF12201C"), ("PanelElevated", "#FF182B25"),
            ("Ink", "#FFEAF6EF"), ("Mute", "#FF93AFA3"), ("Faint", "#FF748E83"), ("Accent", "#FF3ED6B5"),
            ("BorderSubtle", "#FF273933"), ("BorderStrong", "#FF2F4A41"));
        jade.Motif = "waves";
        jade.Rail = "floating";
        jade.RadiusButton = 12;
        jade.RadiusCard = 18;
        jade.RadiusPanel = 16;
        jade.Motion = 1.2;
        jade.Tagline = "浮岛导航 · 青波底纹";

        var sakura = Skin("sakura", "樱粉", false,
            ("Bg", "#FF130D11"), ("BgDeep", "#FF0F0A0E"), ("Panel", "#FF20161E"), ("PanelElevated", "#FF2A1D29"),
            ("Ink", "#FFFBEEF3"), ("Mute", "#FFB49CA8"), ("Faint", "#FF967F8B"), ("Accent", "#FFFF8FAB"),
            ("BorderSubtle", "#FF43303C"), ("BorderStrong", "#FF583D4E"));
        sakura.Motif = "petals";
        sakura.Rail = "floating";
        sakura.Glow = "lower";
        sakura.RadiusButton = 10;
        sakura.RadiusCard = 18;
        sakura.RadiusPanel = 16;
        sakura.Motion = 1.25;
        sakura.Tagline = "浮岛导航 · 花瓣底纹";

        var nebula = Skin("nebula", "星云紫", false,
            ("Bg", "#FF0E0B17"), ("BgDeep", "#FF0A0812"), ("Panel", "#FF181228"), ("PanelElevated", "#FF211A38"),
            ("Ink", "#FFF0EAFB"), ("Mute", "#FFA79ABF"), ("Faint", "#FF897CA6"), ("Accent", "#FFA78BFA"),
            ("BorderSubtle", "#FF382F4D"), ("BorderStrong", "#FF493C66"));
        nebula.Motif = "stars";
        nebula.Glow = "wide";
        nebula.RadiusCard = 14;
        nebula.Motion = 1.1;
        nebula.Tagline = "宽幅光晕 · 星尘底纹";

        var paper = Skin("paper", "纸白", true,
            ("Bg", "#FFF5F0E6"), ("BgDeep", "#FFECE4D3"), ("Panel", "#FFFFFFFF"), ("PanelElevated", "#FFEFE8D8"),
            ("Ink", "#FF201B14"), ("Mute", "#FF5E5648"), ("Faint", "#FF6D6455"), ("Accent", "#FF8B5E16"),
            ("BorderSubtle", "#FFCEC4B1"), ("BorderStrong", "#FFBCAF95"));
        paper.Motif = "grain";
        paper.RadiusButton = 5;
        paper.RadiusCard = 10;
        paper.RadiusPanel = 6;
        paper.Motion = 0.85;
        paper.Tagline = "纸面纹理 · 清爽利落";

        return [gold, midnight, jade, sakura, nebula, paper];
    }
}
