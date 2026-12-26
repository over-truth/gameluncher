using GameLauncher.Theming;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using Windows.Storage.Pickers;
using Windows.UI;
using WinRT.Interop;

namespace GameLauncher.Views;

public sealed partial class SettingsPage : Page
{
    private bool _themeHooked;
    private bool _syncing;
    private bool _fromLocalControl;

    public SettingsPage()
    {
        InitializeComponent();
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    private ThemeService Theme => ThemeService.Current!;

    private void OnLoaded(object sender, RoutedEventArgs args)
    {
        if (ThemeService.Current is { } theme && !_themeHooked)
        {
            theme.Changed += OnThemeChanged;
            _themeHooked = true;
        }

        RefreshAll();
    }

    private void OnUnloaded(object sender, RoutedEventArgs args)
    {
        if (ThemeService.Current is { } theme && _themeHooked)
        {
            theme.Changed -= OnThemeChanged;
            _themeHooked = false;
        }
    }

    private void OnThemeChanged()
    {
        // Slider/picker drags raise this constantly; rebuilding the skin cards
        // mid-drag would churn layout, so only external changes rebuild them.
        if (!_fromLocalControl)
            RebuildSkinCards();
        SyncAccentControls();
        SyncWallpaperControls();
        ActiveSkinText.Text = $"当前：{Theme.ActiveSkin.Name}";
    }

    private void RefreshAll()
    {
        RebuildSkinCards();
        SyncAccentControls();
        SyncWallpaperControls();
        SyncExternalKeyControls();
        ActiveSkinText.Text = $"当前：{Theme.ActiveSkin.Name}";
    }

    /// <summary>Runs a ThemeService mutation whose Changed event should not rebuild the skin grid.</summary>
    private void ApplyLocal(Action mutation)
    {
        _fromLocalControl = true;
        try
        {
            mutation();
        }
        finally
        {
            _fromLocalControl = false;
        }
    }

    // ---- Skin cards ----

    private void RebuildSkinCards()
    {
        SkinsPanel.Children.Clear();
        var skins = Theme.AllSkins;
        for (var start = 0; start < skins.Count; start += 3)
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12 };
            foreach (var skin in skins.Skip(start).Take(3))
                row.Children.Add(BuildSkinCard(skin));
            SkinsPanel.Children.Add(row);
        }
    }

    private Button BuildSkinCard(SkinDefinition skin)
    {
        var theme = Theme;
        var active = theme.Settings.SkinId == skin.Id;
        var accent = theme.ResolveSkinColor(skin, "Accent");
        if (!skin.IsBuiltIn)
            accent = ColorUtil.NormalizeAccent(accent, skin.IsLight);
        var onAccent = ColorUtil.OnAccentFor(accent);

        Brush Preview(string token) => new SolidColorBrush(theme.ResolveSkinColor(skin, token));

        var swatchRow = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            VerticalAlignment = VerticalAlignment.Center,
        };
        swatchRow.Children.Add(new Border
        {
            Width = 24,
            Height = 24,
            CornerRadius = new CornerRadius(6),
            Background = Preview("PanelElevated"),
        });
        swatchRow.Children.Add(new Border
        {
            CornerRadius = new CornerRadius(7),
            Background = new SolidColorBrush(accent),
            Padding = new Thickness(8, 3, 8, 3),
            VerticalAlignment = VerticalAlignment.Center,
            Child = new TextBlock
            {
                Text = "启动",
                FontSize = 10,
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                Foreground = new SolidColorBrush(onAccent),
            },
        });

        var preview = new Border
        {
            Height = 48,
            CornerRadius = new CornerRadius(Math.Max(3, skin.RadiusCard - 4)),
            Background = Preview("Panel"),
            BorderBrush = Preview("BorderSubtle"),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(10, 0, 10, 0),
            Child = swatchRow,
        };

        var kind = skin.IsBuiltIn
            ? skin.IsLight ? "内置 · 浅色" : "内置"
            : "我的皮肤";
        if (!string.IsNullOrEmpty(skin.Tagline))
            kind += $" · {skin.Tagline}";
        if (active)
            kind += " · 当前使用";

        var content = new StackPanel { Spacing = 8, HorizontalAlignment = HorizontalAlignment.Stretch };
        content.Children.Add(preview);
        content.Children.Add(new TextBlock
        {
            Text = skin.Name,
            FontSize = 13,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            Foreground = Preview("Ink"),
        });
        content.Children.Add(new TextBlock
        {
            Text = kind,
            FontSize = 10,
            Foreground = Preview("Mute"),
        });

        var card = new Button
        {
            Content = content,
            Style = (Style)Application.Current.Resources["QuietButton"],
            Width = 164,
            CornerRadius = new CornerRadius(skin.RadiusCard),
            Padding = new Thickness(10),
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Background = Preview("Bg"),
            BorderBrush = new SolidColorBrush(active ? accent : theme.ResolveSkinColor(skin, "BorderSubtle")),
            BorderThickness = new Thickness(active ? 2 : 1),
        };
        HandCursor.Apply(card);
        card.Click += (_, _) => Theme.ApplySkin(skin.Id);
        return card;
    }

    // ---- Accent mode ----

    private void SyncAccentControls()
    {
        var theme = Theme;
        PaintModeButton(AccentSkinBtn, AccentMode.Skin);
        PaintModeButton(AccentFollowBtn, AccentMode.FollowGame);
        PaintModeButton(AccentCustomBtn, AccentMode.Custom);

        AccentModeHint.Text = theme.AccentMode switch
        {
            AccentMode.FollowGame => "切换到不同游戏时，强调色会随该游戏的主视觉自动变化；展厅光晕始终跟随主视觉，不受此开关影响。",
            AccentMode.Custom => "自选强调色。悬停、按下等派生色和强调色块上的文字颜色都会自动计算。",
            _ => "所有页面使用当前皮肤自带的强调色。",
        };

        var custom = theme.AccentMode == AccentMode.Custom;
        CustomColorRow.Visibility = custom ? Visibility.Visible : Visibility.Collapsed;
        if (custom)
        {
            _syncing = true;
            try
            {
                if (ColorUtil.ParseHex(theme.Settings.CustomAccentHex) is { } color)
                    CustomColorPicker.Color = color;
            }
            finally
            {
                _syncing = false;
            }

            CustomAccentText.Text = theme.Settings.CustomAccentHex;
        }
    }

    private void PaintModeButton(Button button, AccentMode mode)
    {
        var active = Theme.AccentMode == mode;
        button.Background = active
            ? ThemeService.BrushOf("AccentBrush")
            : ThemeService.BrushOf("PanelElevatedBrush");
        button.Foreground = active
            ? ThemeService.BrushOf("OnAccentBrush")
            : ThemeService.BrushOf("InkBrush");
        button.BorderBrush = active
            ? ThemeService.BrushOf("AccentBrush")
            : ThemeService.BrushOf("BorderStrongBrush");
    }

    private void OnAccentModeClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string tag } &&
            Enum.TryParse<AccentMode>(tag, ignoreCase: true, out var mode))
        {
            ApplyLocal(() => Theme.SetAccentMode(mode));
        }
    }

    private void OnCustomColorChanged(ColorPicker sender, ColorChangedEventArgs args)
    {
        if (_syncing)
            return;
        ApplyLocal(() => Theme.SetCustomAccent(args.NewColor));
    }

    // ---- Wallpaper & glow ----

    private void SyncWallpaperControls()
    {
        _syncing = true;
        try
        {
            WallpaperDimSlider.Value = Theme.Settings.WallpaperDim;
            GlowSlider.Value = Theme.Settings.GlowIntensity;
            PatternSlider.Value = Theme.Settings.PatternIntensity;
        }
        finally
        {
            _syncing = false;
        }

        var path = Theme.Settings.WallpaperPath;
        WallpaperPathText.Text = string.IsNullOrWhiteSpace(path)
            ? "未设置（使用皮肤纯色背景）"
            : Path.GetFileName(path);
        ToolTipService.SetToolTip(WallpaperPathText, path);
    }

    private void OnWallpaperDimChanged(object sender, RangeBaseValueChangedEventArgs args)
    {
        if (_syncing)
            return;
        ApplyLocal(() => Theme.SetWallpaperDim(args.NewValue));
    }

    private void OnGlowChanged(object sender, RangeBaseValueChangedEventArgs args)
    {
        if (_syncing)
            return;
        ApplyLocal(() => Theme.SetGlowIntensity(args.NewValue));
    }

    private void OnPatternChanged(object sender, RangeBaseValueChangedEventArgs args)
    {
        if (_syncing)
            return;
        ApplyLocal(() => Theme.SetPatternIntensity(args.NewValue));
    }

    private async void OnPickWallpaper(object sender, RoutedEventArgs e)
    {
        var picker = new FileOpenPicker();
        InitializeWithWindow.Initialize(picker, WindowNative.GetWindowHandle(App.Window));
        picker.FileTypeFilter.Add(".png");
        picker.FileTypeFilter.Add(".jpg");
        picker.FileTypeFilter.Add(".jpeg");
        picker.FileTypeFilter.Add(".webp");
        picker.FileTypeFilter.Add(".bmp");
        var file = await picker.PickSingleFileAsync();
        if (file is not null)
            Theme.SetWallpaper(file.Path);
    }

    private void OnClearWallpaper(object sender, RoutedEventArgs e) => Theme.SetWallpaper(null);

    private void OnResetDefaults(object sender, RoutedEventArgs e)
    {
        Theme.ResetDefaults();
        SetStatus("已恢复默认：曜金皮肤、跟随皮肤强调色、无壁纸。导入的皮肤包仍保留在列表里。");
    }

    // ---- Skin packs ----

    private async void OnExportSkin(object sender, RoutedEventArgs e)
    {
        var picker = new FileSavePicker();
        InitializeWithWindow.Initialize(picker, WindowNative.GetWindowHandle(App.Window));
        picker.SuggestedStartLocation = PickerLocationId.DocumentsLibrary;
        picker.SuggestedFileName = Theme.ActiveSkin.Id;
        picker.FileTypeChoices.Add("皮肤包", new List<string> { ".zip" });
        var file = await picker.PickSaveFileAsync();
        if (file is null)
            return;

        try
        {
            Theme.ExportSkinPack(file.Path);
            SetStatus($"已导出「{Theme.ActiveSkin.Name}」到 {file.Name}。");
        }
        catch (Exception ex)
        {
            SetStatus($"导出失败：{ex.Message}");
        }
    }

    private async void OnImportSkin(object sender, RoutedEventArgs e)
    {
        var picker = new FileOpenPicker();
        InitializeWithWindow.Initialize(picker, WindowNative.GetWindowHandle(App.Window));
        picker.FileTypeFilter.Add(".zip");
        picker.FileTypeFilter.Add(".json");
        var file = await picker.PickSingleFileAsync();
        if (file is null)
            return;

        try
        {
            var skin = await Task.Run(() => Theme.ImportSkinPack(file.Path));
            SetStatus($"已导入并启用「{skin.Name}」。");
        }
        catch (Exception ex)
        {
            SetStatus($"导入失败：{ex.Message}");
        }
    }

    // ---- External metadata providers ----

    private void SyncExternalKeyControls()
    {
        SteamGridDbKeyBox.Password = Theme.Settings.SteamGridDbApiKey ?? "";
        IgdbClientIdBox.Text = Theme.Settings.IgdbClientId ?? "";
        IgdbClientSecretBox.Password = Theme.Settings.IgdbClientSecret ?? "";
    }

    private void SetExternalStatus(string text)
    {
        ExternalKeysStatusText.Text = text;
        ExternalKeysStatusText.Visibility = Visibility.Visible;
    }

    private void OnSaveExternalKeys(object sender, RoutedEventArgs e)
    {
        Theme.Settings.SteamGridDbApiKey = SteamGridDbKeyBox.Password.Trim();
        Theme.Settings.IgdbClientId = IgdbClientIdBox.Text.Trim();
        Theme.Settings.IgdbClientSecret = IgdbClientSecretBox.Password.Trim();
        Theme.SaveNow();
        App.Metadata.ConfigureExternal(
            Theme.Settings.SteamGridDbApiKey,
            Theme.Settings.IgdbClientId,
            Theme.Settings.IgdbClientSecret);
        var state = App.Metadata.HasSteamGridDb || App.Metadata.HasIgdb
            ? $"已保存。SteamGridDB：{(App.Metadata.HasSteamGridDb ? "官方 API" : "免密钥公开接口")}；IGDB：{(App.Metadata.HasIgdb ? "官方 API" : "Wikidata/Wikipedia 免密钥源")}。点「立刻补全全库」马上生效，之后启动时也会自动补缺失项。"
            : "已保存（当前无密钥，将使用免密钥来源：SteamGridDB 公开接口 + Wikidata/Wikipedia + Steam 官方字段，自动补齐照常工作）。";
        SetExternalStatus(state);
    }

    private async void OnEnrichAllExternal(object sender, RoutedEventArgs e)
    {
        SetExternalStatus("正在补全全库（免密钥来源自动运行；已填密钥时走官方 API），请稍候（离开本页不影响）…");
        try
        {
            var records = App.Library.ListGames().ToList();
            await App.Metadata.EnrichExternalAsync(App.Library, records, _ => { }, CancellationToken.None);
            SetExternalStatus("补全完成，已写入数据库。回到「游戏库」即可看到新封面、开发商与年份；锁定元数据的游戏未被改动。");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            SetExternalStatus($"补全中断：{ex.Message}");
        }
    }

    private void SetStatus(string text)
    {
        SkinPackStatusText.Text = text;
        SkinPackStatusText.Visibility = Visibility.Visible;
    }
}
