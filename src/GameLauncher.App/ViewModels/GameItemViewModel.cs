using GameLauncher.Core.Launching;
using GameLauncher.Core.Metadata;
using GameLauncher.Core.Models;
using GameLauncher.Theming;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.UI;

namespace GameLauncher.ViewModels;

public sealed class GameItemViewModel : Observable
{
    private static readonly Color[] Palette =
    [
        Color.FromArgb(255, 47, 58, 84),
        Color.FromArgb(255, 92, 58, 48),
        Color.FromArgb(255, 38, 78, 70),
        Color.FromArgb(255, 92, 72, 38),
        Color.FromArgb(255, 62, 48, 92),
        Color.FromArgb(255, 36, 68, 96),
        Color.FromArgb(255, 96, 42, 64),
        Color.FromArgb(255, 48, 78, 44),
    ];

    private GameRecord _record;
    private bool _selected;
    private LaunchState _state;
    private double _cardWidth = 168;
    private double _coverHeight = 240;
    private ImageSource? _cover;
    private ImageSource? _hero;
    private ImageSource? _logo;
    private bool _coverLoaded;
    private bool _heroLoaded;
    private bool _logoLoaded;
    private bool _portrait;
    private bool _portraitKnown;
    private bool _isPresent;
    private bool _presenceKnown;

    public GameItemViewModel(GameRecord record)
    {
        _record = record;
        var hash = 0;
        foreach (var ch in record.Title)
            hash = unchecked(hash * 31 + ch);
        var color = Palette[Math.Abs(hash) % Palette.Length];
        Placeholder = new SolidColorBrush(color);
        // Images load lazily on first use: creating BitmapImages for every game
        // up front makes WinUI decode all covers/heroes during startup.
    }

    public GameRecord Record => _record;

    public string Title => _record.Title;
    public string Initial
    {
        get
        {
            var trimmed = _record.Title.Trim();
            return trimmed.Length == 0 ? "?" : trimmed[..1].ToUpperInvariant();
        }
    }

    public string PlatformLabel
    {
        get
        {
            var platform = Labels.PlatformName(_record.Platform);
            return string.IsNullOrWhiteSpace(_record.Folder) ? platform : $"{platform} · {_record.Folder}";
        }
    }

    public string GenreLabel => Labels.GenreName(_record.Genre);
    public string? Summary => string.IsNullOrWhiteSpace(_record.Summary) ? null : _record.Summary.Trim();
    public string? ProgressNote => string.IsNullOrWhiteSpace(_record.ProgressNote) ? null : _record.ProgressNote.Trim();
    public bool HasProgressNote => ProgressNote is not null;
    public IReadOnlyList<string> Tags => _record.Tags;
    public string PlayStatusLabel => Labels.PlayStatusName(_record.PlayStatus);
    public Visibility PlayStatusVisibility => !IsRunning && _record.PlayStatus != PlayStatus.None ? Visibility.Visible : Visibility.Collapsed;
    public Brush PlayStatusBrush => new SolidColorBrush(Labels.PlayStatusColor(_record.PlayStatus));
    public string HeroSubtitle
    {
        get
        {
            var state = IsRunning ? $"{StateBadge}   ·   " : IsMissing ? "未找到   ·   " : "";
            var size = _record.DiskSizeBytes > 0 ? $"   ·   {Labels.FormatBytes(_record.DiskSizeBytes)}" : "";
            return $"{state}{PlatformLabel}   ·   {GenreLabel}   ·   {Labels.LastPlayed(_record.LastPlayedAt)}   ·   {Labels.PlayTime(_record.PlayTimeSeconds)}{size}";
        }
    }

    public string ContinueMeta => IsRunning ? StateBadge : Labels.LastPlayed(_record.LastPlayedAt);
    public string StateBadge => _state == LaunchState.Starting ? "正在启动" : "正在运行";
    public ImageSource? Cover
    {
        get
        {
            if (!_coverLoaded)
            {
                _cover = Load(_record.CoverPath, 480);
                _coverLoaded = true;
            }

            return _cover;
        }
    }

    public ImageSource? Hero
    {
        get
        {
            if (!_heroLoaded)
            {
                _hero = Load(_record.HeroPath ?? _record.CoverPath, 1280);
                _heroLoaded = true;
            }

            return _hero;
        }
    }

    public ImageSource? Logo
    {
        get
        {
            if (!_logoLoaded)
            {
                _logo = Load(_record.LogoPath, 640);
                _logoLoaded = true;
            }

            return _logo;
        }
    }

    public bool HasLogo => Logo is not null;
    public Visibility LogoVisibility => HasLogo ? Visibility.Visible : Visibility.Collapsed;
    public Visibility TitleVisibility => HasLogo ? Visibility.Collapsed : Visibility.Visible;

    public Stretch CoverStretch
    {
        get
        {
            if (!_portraitKnown)
            {
                _portrait = ImageSize.IsPortrait(_record.CoverPath);
                _portraitKnown = true;
            }

            return _portrait ? Stretch.UniformToFill : Stretch.Uniform;
        }
    }
    public double CardWidth
    {
        get => _cardWidth;
        set
        {
            if (Math.Abs(_cardWidth - value) < 0.1)
                return;
            _cardWidth = value;
            OnPropertyChanged(nameof(CardWidth));
        }
    }

    public double CoverHeight
    {
        get => _coverHeight;
        set
        {
            if (Math.Abs(_coverHeight - value) < 0.1)
                return;
            _coverHeight = value;
            OnPropertyChanged(nameof(CoverHeight));
            OnPropertyChanged(nameof(CardHeight));
        }
    }

    public double CardHeight => _coverHeight + 60;
    public Brush Placeholder { get; }
    // Focus ring uses the neutral ink surface (white ring reads over any
    // cover art); the shared brush instance is mutated in place by
    // ThemeService, so the border recolors live without re-evaluating.
    public Brush AccentBorder => _selected
        ? ThemeService.Current?.GetBrush("InkBrush") ?? new SolidColorBrush(Color.FromArgb(255, 246, 241, 231))
        : ThemeService.TransparentBrush;
    public Visibility FavoriteVisibility => _record.IsFavorite ? Visibility.Visible : Visibility.Collapsed;
    public Visibility LetterVisibility => Cover is null ? Visibility.Visible : Visibility.Collapsed;
    public Visibility PortraitVisibility => Cover is not null && CoverStretch == Stretch.UniformToFill ? Visibility.Visible : Visibility.Collapsed;
    public Visibility WideVisibility => Cover is not null && CoverStretch != Stretch.UniformToFill ? Visibility.Visible : Visibility.Collapsed;
    public Visibility SummaryVisibility => Summary is null ? Visibility.Collapsed : Visibility.Visible;
    // Cached: bindings query IsMissing many times per refresh, and each
    // uncached check is a synchronous File.Exists on the UI thread.
    public bool IsMissing
    {
        get
        {
            if (!_presenceKnown)
            {
                _isPresent = InstallStatus.IsPresent(_record);
                _presenceKnown = true;
            }

            return !_isPresent;
        }
    }
    public Visibility MissingVisibility => IsMissing ? Visibility.Visible : Visibility.Collapsed;
    public Visibility RunningVisibility => IsRunning ? Visibility.Visible : Visibility.Collapsed;
    public string PlayGlyph => _state switch
    {
        LaunchState.Starting => "\uE823",
        LaunchState.Running => "\uE73E",
        _ => IsMissing ? "\uE8B7" : "\uE768",
    };
    public bool CanPlay => !IsRunning;
    public string LaunchLabel => _state switch
    {
        LaunchState.Starting => "取消等待",
        LaunchState.Running => "正在运行",
        _ => IsMissing ? "定位文件" : "启动",
    };
    public Visibility MoreLaunchVisibility => !IsRunning && !IsMissing && _record.Profiles.Count > 1 ? Visibility.Visible : Visibility.Collapsed;

    public bool IsRunning => _state != LaunchState.Idle;

    public LaunchState State
    {
        get => _state;
        set
        {
            if (_state == value)
                return;
            _state = value;
            NotifyPresence();
        }
    }

    public bool IsSelected
    {
        get => _selected;
        set
        {
            if (_selected == value)
                return;
            _selected = value;
            OnPropertyChanged(nameof(IsSelected));
            OnPropertyChanged(nameof(AccentBorder));
        }
    }

    public RelayCommand? OpenCommand { get; set; }
    public RelayCommand? PlayCommand { get; set; }

    public void Refresh(GameRecord record)
    {
        _record = record;
        _cover = null;
        _hero = null;
        _logo = null;
        _coverLoaded = false;
        _heroLoaded = false;
        _logoLoaded = false;
        _portraitKnown = false;
        _presenceKnown = false;
        OnPropertyChanged(nameof(Title));
        OnPropertyChanged(nameof(Initial));
        OnPropertyChanged(nameof(PlatformLabel));
        OnPropertyChanged(nameof(GenreLabel));
        OnPropertyChanged(nameof(Summary));
        OnPropertyChanged(nameof(SummaryVisibility));
        OnPropertyChanged(nameof(ProgressNote));
        OnPropertyChanged(nameof(HasProgressNote));
        OnPropertyChanged(nameof(Tags));
        OnPropertyChanged(nameof(PlayStatusLabel));
        OnPropertyChanged(nameof(PlayStatusBrush));
        NotifyPresence();
    }

    private void NotifyPresence()
    {
        OnPropertyChanged(nameof(HeroSubtitle));
        OnPropertyChanged(nameof(ContinueMeta));
        OnPropertyChanged(nameof(Cover));
        OnPropertyChanged(nameof(Hero));
        OnPropertyChanged(nameof(Logo));
        OnPropertyChanged(nameof(HasLogo));
        OnPropertyChanged(nameof(LogoVisibility));
        OnPropertyChanged(nameof(TitleVisibility));
        OnPropertyChanged(nameof(CoverStretch));
        OnPropertyChanged(nameof(FavoriteVisibility));
        OnPropertyChanged(nameof(PlayStatusVisibility));
        OnPropertyChanged(nameof(LetterVisibility));
        OnPropertyChanged(nameof(PortraitVisibility));
        OnPropertyChanged(nameof(WideVisibility));
        OnPropertyChanged(nameof(IsMissing));
        OnPropertyChanged(nameof(MissingVisibility));
        OnPropertyChanged(nameof(RunningVisibility));
        OnPropertyChanged(nameof(PlayGlyph));
        OnPropertyChanged(nameof(CanPlay));
        OnPropertyChanged(nameof(LaunchLabel));
        OnPropertyChanged(nameof(MoreLaunchVisibility));
        OnPropertyChanged(nameof(IsRunning));
        OnPropertyChanged(nameof(State));
        OnPropertyChanged(nameof(StateBadge));
    }

    private static BitmapImage? Load(string? path, int decodeWidth)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
            return null;
        var image = new BitmapImage
        {
            CreateOptions = BitmapCreateOptions.IgnoreImageCache,
            DecodePixelWidth = decodeWidth,
            UriSource = new Uri(Path.GetFullPath(path)),
        };
        return image;
    }
}
