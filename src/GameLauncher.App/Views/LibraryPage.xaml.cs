using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Runtime.InteropServices.WindowsRuntime;
using GameLauncher;
using GameLauncher.Core.Launching;
using GameLauncher.Core.Media;
using GameLauncher.Core.Metadata;
using GameLauncher.Core.Models;
using GameLauncher.Core.Search;
using GameLauncher.Theming;
using GameLauncher.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.ApplicationModel.DataTransfer;
using Windows.Graphics.Imaging;
using Windows.Storage.Pickers;
using Windows.Storage.Streams;
using Windows.System;
using Windows.UI;
using WinRT.Interop;

namespace GameLauncher.Views;

public sealed partial class LibraryPage : Page
{
    private enum BuiltInShelf
    {
        All,
        Playing,
        Unplayed,
        Completed,
        Favorites,
        Custom,
    }

    private enum RandomScope
    {
        AllPlayable,
        Unplayed,
        Playing,
        Favorites,
        CurrentView,
    }

    private readonly List<GameItemViewModel> _all = [];
    private readonly ObservableCollection<GameItemViewModel> _shown = [];
    private readonly List<SmartShelfRecord> _customShelves = [];
    private readonly Random _rng = new();

    private bool _hall = true;
    private bool _favoritesOnly;
    private bool _unplayedOnly;
    private PlayStatus? _statusFilter;
    private string? _tagFilter;
    private BuiltInShelf _activeBuiltIn = BuiltInShelf.All;
    private Guid? _activeCustomShelfId;

    private int _gridDensity = 1; // 0=Small, 1=Medium, 2=Large
    private double _hallCoverHeight = 216;
    private int _detailTab; // 0=Overview, 1=Launch, 2=Save, 3=Media
    private bool _bigPicture;
    private GameItemViewModel? _selectedItem;
    private bool _suspend;
    private CancellationTokenSource? _enrich;
    private CancellationTokenSource? _accentCts;
    private bool _themeHooked;
    private CancellationTokenSource? _randomCts;
    private CancellationTokenSource? _shotsCts;
    private (Guid Id, string? Problem)? _reveal;
    private ImageSource? _currentBackdrop;

    private readonly List<Action> _shelfCycleActions = [];
    private int _activeShelfIndex;

    private IReadOnlyList<ScreenshotItem> _screenshots = [];
    private int _lightboxIndex;

    private RandomScope _randomScope = RandomScope.AllPlayable;
    private GameItemViewModel? _randomPicked;

    public LibraryPage()
    {
        InitializeComponent();
        FilterPlatformBox.ItemsSource = Labels.PlatformFilters;
        FilterPlatformBox.SelectedIndex = 0;
        FilterGenreBox.ItemsSource = Labels.GenreFilters;
        FilterGenreBox.SelectedIndex = 0;
        SortBox.ItemsSource = Labels.Sorts;
        SortBox.SelectedIndex = 0;
        GameGenreBox.ItemsSource = Labels.AllGenres;
        DetailStatusBox.ItemsSource = Labels.AllPlayStatuses;
        KindBox.ItemsSource = Labels.LaunchKinds;
        Covers.ItemsSource = _shown;
        Filmstrip.ItemsSource = _shown;
        HallView.SizeChanged += OnHallViewSizeChanged;
        HandCursor.Apply(HeroNoteButton);
        BuildSuggestedTags();
        SelectDetailTab(0);
        UpdateDensityButtons();
        HookSegmentHover(SizeSmallButton, () => _gridDensity == 0);
        HookSegmentHover(SizeMediumButton, () => _gridDensity == 1);
        HookSegmentHover(SizeLargeButton, () => _gridDensity == 2);
        HookSegmentHover(HallButton, () => _hall);
        HookSegmentHover(GridButton, () => !_hall);

        Loaded += (_, _) =>
        {
            App.Launcher.ActivityChanged += OnActivity;
            if (ThemeService.Current is { } theme && !_themeHooked)
            {
                theme.Changed += OnThemeChanged;
                _themeHooked = true;
            }

            Reload();
            ApplyReveal();
            RefreshThemeSurfaces();
        };
        Unloaded += (_, _) =>
        {
            App.Launcher.ActivityChanged -= OnActivity;
            if (ThemeService.Current is { } theme && _themeHooked)
            {
                theme.Changed -= OnThemeChanged;
                _themeHooked = false;
            }
            _enrich?.Cancel();
            _accentCts?.Cancel();
            _randomCts?.Cancel();
            _shotsCts?.Cancel();
            App.Music.PreviewGame(null);
        };
    }

    public GameItemViewModel? Current => _selectedItem ?? (Filmstrip.SelectedItem as GameItemViewModel);

    public string CurrentGamepadHint
    {
        get
        {
            if (ScreenshotLightbox.Visibility == Visibility.Visible)
                return "[←/→] 切换截图   [A] 设为展厅背景   [B] 关闭预览";
            if (RandomOverlay.Visibility == Visibility.Visible)
                return "[A] 就玩它   [Y] 再抽一次   [←/→] 换范围   [B] 关闭";
            if (DetailPane.Visibility == Visibility.Visible)
                return "[A] 启动   [LB/RB] 切换详情分页   [X/B] 关闭详情";
            return "[←/→] 切游戏   [A] 启动   [X] 详情   [Y] 抽游   [LB/RB] 切货架   [Menu] 快启   [View] 全屏";
        }
    }

    public void SetBigPictureMode(bool enabled)
    {
        _bigPicture = enabled;
        HeaderBar.Visibility = enabled ? Visibility.Collapsed : Visibility.Visible;
        if (enabled)
        {
            _hall = true;
            DetailPane.Visibility = Visibility.Collapsed;
        }

        Present();
    }

    public bool HandleGamepad(GamepadAction action)
    {
        if (ScreenshotLightbox.Visibility == Visibility.Visible)
        {
            switch (action)
            {
                case GamepadAction.Left:
                    StepLightbox(-1);
                    return true;
                case GamepadAction.Right:
                    StepLightbox(1);
                    return true;
                case GamepadAction.Confirm:
                    OnLightboxSetHero(this, new RoutedEventArgs());
                    return true;
                case GamepadAction.Back:
                    CloseLightbox();
                    return true;
            }

            return true;
        }

        if (RandomOverlay.Visibility == Visibility.Visible)
        {
            switch (action)
            {
                case GamepadAction.Confirm:
                    if (_randomPicked is not null)
                        OnPlayRandom(this, new RoutedEventArgs());
                    return true;
                case GamepadAction.Random:
                    _ = SpinRandomAsync();
                    return true;
                case GamepadAction.Left:
                    CycleRandomScope(-1);
                    return true;
                case GamepadAction.Right:
                    CycleRandomScope(1);
                    return true;
                case GamepadAction.Back:
                    CloseRandomOverlay();
                    return true;
            }

            return true;
        }

        if (DetailPane.Visibility == Visibility.Visible)
        {
            switch (action)
            {
                case GamepadAction.Back:
                case GamepadAction.Details:
                    DetailPane.Visibility = Visibility.Collapsed;
                    return true;
                case GamepadAction.PrevShelf:
                    SelectDetailTab((_detailTab + 3) % 4);
                    return true;
                case GamepadAction.NextShelf:
                    SelectDetailTab((_detailTab + 1) % 4);
                    return true;
                case GamepadAction.Confirm:
                    if (Current is not null)
                        _ = PrimaryAction(Current);
                    return true;
            }
        }

        switch (action)
        {
            case GamepadAction.Left:
                MoveSelection(-1);
                return true;
            case GamepadAction.Right:
                MoveSelection(1);
                return true;
            case GamepadAction.Up:
                if (!_hall)
                    MoveSelection(-4);
                return true;
            case GamepadAction.Down:
                if (!_hall)
                    MoveSelection(4);
                return true;
            case GamepadAction.Confirm:
                if (Current is not null)
                    _ = PrimaryAction(Current);
                return true;
            case GamepadAction.Details:
                OnToggleDetail(this, new RoutedEventArgs());
                return true;
            case GamepadAction.Random:
                OpenRandomPicker();
                return true;
            case GamepadAction.PrevShelf:
                CycleShelf(-1);
                return true;
            case GamepadAction.NextShelf:
                CycleShelf(1);
                return true;
            case GamepadAction.Back:
                if (DetailPane.Visibility == Visibility.Visible)
                {
                    DetailPane.Visibility = Visibility.Collapsed;
                    return true;
                }

                if (_activeBuiltIn != BuiltInShelf.All || _tagFilter is not null)
                {
                    ClearShelfFilters();
                    ApplyFilter();
                    return true;
                }

                return false;
            default:
                return false;
        }
    }

    private void MoveSelection(int delta)
    {
        if (_shown.Count == 0)
            return;
        var index = Current is null ? 0 : _shown.IndexOf(Current);
        if (index < 0)
            index = 0;
        var next = Math.Clamp(index + delta, 0, _shown.Count - 1);
        SelectGame(_shown[next], scrollFilmstrip: true);
        if (!_hall)
            Covers.ScrollIntoView(_shown[next]);
    }

    private void CycleShelf(int delta)
    {
        if (_shelfCycleActions.Count == 0)
            return;
        var next = (_activeShelfIndex + delta + _shelfCycleActions.Count) % _shelfCycleActions.Count;
        _shelfCycleActions[next]();
    }

    private void CycleRandomScope(int delta)
    {
        var values = Enum.GetValues<RandomScope>();
        var idx = Array.IndexOf(values, _randomScope);
        _randomScope = values[(idx + delta + values.Length) % values.Length];
        RebuildRandomScopes();
        _ = SpinRandomAsync();
    }

    public void ReloadExternal() => Reload();

    public void ToggleView()
    {
        _hall = !_hall;
        Present();
    }

    public void OpenRandomPicker()
    {
        RandomOverlay.Visibility = Visibility.Visible;
        RebuildRandomScopes();
        _ = SpinRandomAsync();
    }

    public bool HandleKey(VirtualKey key, bool ctrl)
    {
        if (ScreenshotLightbox.Visibility == Visibility.Visible)
        {
            if (key == VirtualKey.Escape)
            {
                CloseLightbox();
                return true;
            }

            if (key == VirtualKey.Left)
            {
                StepLightbox(-1);
                return true;
            }

            if (key == VirtualKey.Right)
            {
                StepLightbox(1);
                return true;
            }

            return true;
        }

        if (RandomOverlay.Visibility == Visibility.Visible)
        {
            if (key == VirtualKey.Escape)
            {
                CloseRandomOverlay();
                return true;
            }

            if (key == VirtualKey.Enter && _randomPicked is not null)
            {
                OnPlayRandom(this, new RoutedEventArgs());
                return true;
            }

            if (key == VirtualKey.Space)
            {
                _ = SpinRandomAsync();
                return true;
            }

            return false;
        }

        if (ctrl && key == VirtualKey.F)
        {
            SearchBox.Focus(FocusState.Keyboard);
            SearchBox.SelectAll();
            return true;
        }

        if (key == VirtualKey.Escape)
        {
            if (HeroNoteEditor.Visibility == Visibility.Visible)
            {
                CloseHeroNoteEditor();
                return true;
            }

            if (DetailPane.Visibility == Visibility.Visible)
            {
                DetailPane.Visibility = Visibility.Collapsed;
                return true;
            }

            if (SearchBox.Text.Length > 0)
            {
                SearchBox.Text = "";
                return true;
            }

            if (_tagFilter is not null || _statusFilter is not null || _favoritesOnly || _unplayedOnly)
            {
                ClearShelfFilters();
                ApplyFilter();
                return true;
            }

            return false;
        }

        if (FocusManager.GetFocusedElement(XamlRoot) is TextBox or ComboBox)
            return false;

        if (key == VirtualKey.Enter)
        {
            if (Current is null)
                return false;
            _ = PlayOrLocate(Current);
            return true;
        }

        if (_hall && _shown.Count > 0 && key is (VirtualKey.Left or VirtualKey.Right))
        {
            var index = Current is null ? 0 : _shown.IndexOf(Current);
            if (index < 0)
                index = 0;
            index = key == VirtualKey.Right ? Math.Min(_shown.Count - 1, index + 1) : Math.Max(0, index - 1);
            SelectGame(_shown[index], scrollFilmstrip: true);
            return true;
        }

        // Type-to-search: typing A-Z or 0-9 jumps straight into the search box (with Pinyin initials support).
        if (!ctrl && TryKeyToChar(key, out var typed))
        {
            SearchBox.Focus(FocusState.Keyboard);
            SearchBox.Text += typed;
            SearchBox.SelectionStart = SearchBox.Text.Length;
            return true;
        }

        return false;
    }

    private static bool TryKeyToChar(VirtualKey key, out char ch)
    {
        if (key is >= VirtualKey.A and <= VirtualKey.Z)
        {
            ch = (char)('a' + (key - VirtualKey.A));
            return true;
        }

        if (key is >= VirtualKey.Number0 and <= VirtualKey.Number9)
        {
            ch = (char)('0' + (key - VirtualKey.Number0));
            return true;
        }

        ch = '\0';
        return false;
    }

    private void Reload()
    {
        var selectedId = Current?.Record.Id;
        _all.Clear();
        foreach (var record in App.Library.ListGames())
        {
            if (record.IsHidden)
                continue;
            var vm = new GameItemViewModel(record) { State = App.Launcher.StateOf(record.Id) };
            ApplyCardSize(vm);
            vm.OpenCommand = new RelayCommand(() => OnCardClicked(vm));
            vm.PlayCommand = new RelayCommand(() => _ = PlayOrLocate(vm));
            _all.Add(vm);
        }

        _customShelves.Clear();
        _customShelves.AddRange(App.Library.ListSmartShelves());

        RefreshGenreFilters();
        RebuildShelvesBar();
        ApplyFilter();

        if (selectedId is Guid id)
        {
            var match = _shown.FirstOrDefault(item => item.Record.Id == id);
            if (match is not null)
                SelectGame(match, scrollFilmstrip: true);
        }

        _enrich?.Cancel();
        _enrich = new CancellationTokenSource();
        var token = _enrich.Token;
        // Enrichment runs synchronously until its first await, so starting it
        // here would block the UI thread (per-game cover file probing) during
        // startup. Let the first paint land, then fill in missing metadata.
        // Snapshot the records now, on the UI thread, before the delay.
        var records = _all.Select(item => item.Record).ToList();
        _ = EnrichDelayedAsync(token, records);
    }

    private async Task EnrichDelayedAsync(CancellationToken token, List<GameRecord> records)
    {
        try
        {
            await Task.Delay(2000, token).ConfigureAwait(false);
            await App.Metadata.EnrichAsync(App.Library, records, record =>
            {
                DispatcherQueue.TryEnqueue(() => ApplyRecord(record));
            }, token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
        }
    }

    private void ApplyRecord(GameRecord record)
    {
        var vm = _all.FirstOrDefault(item => item.Record.Id == record.Id);
        if (vm is null)
            return;
        var genreChanged = vm.Record.Genre != record.Genre;
        vm.Refresh(record);
        if (genreChanged)
            RefreshGenreFilters();
        if (genreChanged && FilterGenreBox.SelectedItem is GenreFilter { Genre: { } filtered } && vm.Record.Genre != filtered)
        {
            ApplyFilter();
            return;
        }

        if (!ReferenceEquals(Current, vm))
            return;
        ShowHero(vm);
    }

    private void OnCardClicked(GameItemViewModel vm)
    {
        if (_hall)
        {
            SelectGame(vm, scrollFilmstrip: true);
            return;
        }

        // In Grid View: stay in Grid View, highlight card, and show/update the Detail Drawer!
        SelectGame(vm, scrollFilmstrip: false);
        DetailPane.Visibility = Visibility.Visible;
        PopulateDetail(vm);
    }

    private void SelectGame(GameItemViewModel vm, bool scrollFilmstrip)
    {
        _selectedItem = vm;
        foreach (var item in _all)
            item.IsSelected = ReferenceEquals(item, vm);

        _suspend = true;
        if (_shown.Contains(vm))
        {
            Filmstrip.SelectedItem = vm;
            if (scrollFilmstrip && _hall)
                Filmstrip.ScrollIntoView(vm);
            Covers.SelectedItem = vm;
        }
        _suspend = false;

        ShowHero(vm);
        if (DetailPane.Visibility == Visibility.Visible)
            PopulateDetail(vm);
    }

    private void PaintLaunch(GameItemViewModel vm)
    {
        LaunchButton.Content = vm.LaunchLabel;
        LaunchButton.IsEnabled = vm.State != LaunchState.Running;
        DetailPlayButton.Content = vm.LaunchLabel;
        DetailPlayButton.IsEnabled = vm.State != LaunchState.Running;
        var session = SessionLine(vm);
        HeroSession.Text = session;
        HeroSession.Visibility = session.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
    }

    private static string SessionLine(GameItemViewModel vm)
    {
        var id = vm.Record.Id;
        switch (vm.State)
        {
            case LaunchState.Starting:
                return "正在启动，检测到游戏进程后才开始计时。一直没反应可以点「取消等待」。";
            case LaunchState.Running:
                return "";
        }

        var week = App.Library.SecondsSince(id, Labels.WeekStart());
        var weekText = week > 0 ? $"   ·   本周 {Labels.PlayTime(week)}" : "";
        var ended = App.Launcher.LastEnded(id);
        switch (ended?.Result)
        {
            case SessionResult.Recorded:
                return $"这一局 {Labels.PlayTime(ended.Seconds)}{weekText}";
            case SessionResult.TooShort:
                return "这一局不到 15 秒，没有计入时长。";
            case SessionResult.TooLong:
                return "这一局超过 24 小时，像是忘了关游戏，没有计入时长。";
            case SessionResult.NotDetected:
                return "没检测到游戏进程，这次没有记时长。如果游戏其实开着，可以在详情里改成直接运行 exe。";
        }

        var last = App.Library.LastSession(id);
        return last is null ? "" : $"上一局 {Labels.PlayTime(last.Seconds)}{weekText}";
    }

    private void ApplyFilter()
    {
        IEnumerable<GameItemViewModel> query = _all;
        var text = SearchBox.Text.Trim();
        var scored = new Dictionary<Guid, int>();

        if (text.Length > 0)
        {
            var matched = new List<GameItemViewModel>();
            foreach (var item in query)
            {
                var best = Math.Max(
                    PinyinSearch.Score(item.Title, text),
                    Math.Max(
                        PinyinSearch.Score(item.PlatformLabel, text),
                        Math.Max(
                            PinyinSearch.Score(item.GenreLabel, text),
                            PinyinSearch.Score(item.Record.Folder, text))));
                foreach (var tag in item.Record.Tags)
                {
                    var tagScore = PinyinSearch.Score(tag, text);
                    if (tagScore > best)
                        best = tagScore;
                }

                if (best > 0)
                {
                    scored[item.Record.Id] = best;
                    matched.Add(item);
                }
            }

            query = matched;
        }

        if (_favoritesOnly)
            query = query.Where(item => item.Record.IsFavorite);

        if (_unplayedOnly)
            query = query.Where(item => item.Record.PlayTimeSeconds == 0 && item.Record.LastPlayedAt is null);

        if (_statusFilter is { } status)
            query = query.Where(item => item.Record.PlayStatus == status);

        if (!string.IsNullOrWhiteSpace(_tagFilter))
            query = query.Where(item => item.Record.Tags.Any(t => t.Equals(_tagFilter, StringComparison.OrdinalIgnoreCase)));

        if (FilterPlatformBox.SelectedItem is PlatformFilter { Platform: { } platform })
            query = query.Where(item => item.Record.Platform == platform);

        if (FilterGenreBox.SelectedItem is GenreFilter { Genre: { } genre })
            query = query.Where(item => item.Record.Genre == genre);

        var sort = SortBox.SelectedItem is SortOption option ? option.Sort : GameSort.Recent;
        if (text.Length > 0)
        {
            query = query
                .OrderByDescending(item => scored.GetValueOrDefault(item.Record.Id))
                .ThenByDescending(item => item.Record.LastPlayedAt ?? DateTimeOffset.MinValue);
        }
        else
        {
            query = sort switch
            {
                GameSort.Name => query.OrderBy(item => item.Title, StringComparer.CurrentCultureIgnoreCase),
                GameSort.PlayTime => query.OrderByDescending(item => item.Record.PlayTimeSeconds).ThenBy(item => item.Title, StringComparer.CurrentCultureIgnoreCase),
                GameSort.Added => query.OrderByDescending(item => item.Record.AddedAt),
                GameSort.Genre => query.OrderBy(item => item.GenreLabel, StringComparer.CurrentCultureIgnoreCase).ThenBy(item => item.Title, StringComparer.CurrentCultureIgnoreCase),
                GameSort.Platform => query.OrderBy(item => item.PlatformLabel, StringComparer.CurrentCultureIgnoreCase).ThenBy(item => item.Title, StringComparer.CurrentCultureIgnoreCase),
                GameSort.Custom => query.OrderBy(item => item.Record.SortOrder).ThenBy(item => item.Title, StringComparer.CurrentCultureIgnoreCase),
                _ => query.OrderByDescending(item => item.Record.LastPlayedAt ?? DateTimeOffset.MinValue).ThenByDescending(item => item.Record.AddedAt),
            };
        }

        var next = query.ToList();
        _suspend = true;
        _shown.Clear();
        foreach (var item in next)
            _shown.Add(item);
        _suspend = false;

        var tagSuffix = string.IsNullOrWhiteSpace(_tagFilter) ? "" : $" · 标签「{_tagFilter}」";
        CountText.Text = _shown.Count == _all.Count
            ? $"{_all.Count} 个游戏{tagSuffix}"
            : $"{_shown.Count} / {_all.Count} 个游戏{tagSuffix}";
        RebuildShelvesBar();
        Present();
    }

    private void Present()
    {
        var emptyLibrary = _all.Count == 0;
        var noMatch = !emptyLibrary && _shown.Count == 0;
        EmptyState.Visibility = emptyLibrary ? Visibility.Visible : Visibility.Collapsed;
        NoMatch.Visibility = noMatch ? Visibility.Visible : Visibility.Collapsed;
        HallView.Visibility = _hall && _shown.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        Covers.Visibility = !_hall && _shown.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        DensityPanel.Visibility = !_hall && _shown.Count > 0 ? Visibility.Visible : Visibility.Collapsed;

        // Hall filmstrip always uses consistent standard card size; Grid uses chosen density.
        foreach (var vm in _all)
            ApplyCardSize(vm);

        var reorder = !_hall && CanReorder;
        Covers.CanReorderItems = reorder;
        Covers.CanDragItems = reorder;
        HintText.Text = reorder ? "拖动封面可自定义排序 · 双击封面直接启动" : (!_hall ? "单击看详情 · 双击直接启动" : "");
        HintText.Visibility = HintText.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        RebuildContinue();
        MarkViewButtons();

        if (_shown.Count == 0)
            return;

        if (Current is null || !_shown.Contains(Current))
            SelectGame(_shown[0], scrollFilmstrip: true);
        else
            ShowHero(Current);
    }

    private void OnHallViewSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (e.NewSize.Height <= 0)
            return;
        // Filmstrip takes ~42% of the hall height (clamped); the hero star
        // row takes the rest. CardHeight = CoverHeight + 60 (title lines),
        // so the strip always fits the window instead of clipping titles.
        var budget = Math.Clamp(e.NewSize.Height * 0.42, 200, 292);
        var coverHeight = budget - 60;
        var heroHeight = Math.Clamp(e.NewSize.Height * 0.52, 260, 430);
        if (Math.Abs(heroHeight - HeroGrid.Height) > 6)
            HeroGrid.Height = heroHeight;
        if (Math.Abs(coverHeight - _hallCoverHeight) < 6)
            return;
        _hallCoverHeight = coverHeight;
        if (_hall)
            Present();
    }

    private void ApplyCardSize(GameItemViewModel vm)
    {
        if (_hall)
        {
            vm.CoverHeight = _hallCoverHeight;
            vm.CardWidth = Math.Round(_hallCoverHeight * 0.7, MidpointRounding.AwayFromZero);
            return;
        }

        (vm.CardWidth, vm.CoverHeight) = _gridDensity switch
        {
            0 => (134, 192),
            2 => (208, 296),
            _ => (168, 240),
        };
    }

    private void PaintSegment(Button button, bool active)
    {
        var ink = (Brush)Application.Current.Resources["InkBrush"];
        // Inside the segmented container the inactive segment is transparent;
        // the container's elevated surface shows through.
        button.Background = active ? ink : new SolidColorBrush(Color.FromArgb(0, 0, 0, 0));
        button.Foreground = active ? (Brush)Application.Current.Resources["OnAccentBrush"] : ink;
        button.BorderBrush = new SolidColorBrush(Color.FromArgb(0, 0, 0, 0));
        button.BorderThickness = new Thickness(0);
        button.Opacity = 1;
    }

    private void HookSegmentHover(Button button, Func<bool> isActive)
    {
        var ink = (Brush)Application.Current.Resources["InkBrush"];
        var onInk = (Brush)Application.Current.Resources["OnAccentBrush"];
        // Template hover darkens the fill; lift active-segment text while
        // hovered so it stays readable (same treatment as shelf pills).
        button.PointerEntered += (_, _) => { if (isActive()) button.Foreground = ink; };
        button.PointerExited += (_, _) => { if (isActive()) button.Foreground = onInk; };
    }

    private void UpdateDensityButtons()
    {
        PaintSegment(SizeSmallButton, _gridDensity == 0);
        PaintSegment(SizeMediumButton, _gridDensity == 1);
        PaintSegment(SizeLargeButton, _gridDensity == 2);
    }

    private void OnSizeSmall(object sender, RoutedEventArgs e)
    {
        _gridDensity = 0;
        UpdateDensityButtons();
        Present();
    }

    private void OnSizeMedium(object sender, RoutedEventArgs e)
    {
        _gridDensity = 1;
        UpdateDensityButtons();
        Present();
    }

    private void OnSizeLarge(object sender, RoutedEventArgs e)
    {
        _gridDensity = 2;
        UpdateDensityButtons();
        Present();
    }

    private void MarkViewButtons()
    {
        PaintSegment(HallButton, _hall);
        PaintSegment(GridButton, !_hall);
    }

    // ---- Smart Shelves ----

    private void RebuildShelvesBar()
    {
        ShelvesBar.Children.Clear();
        _shelfCycleActions.Clear();
        _activeShelfIndex = 0;

        var playingCount = _all.Count(g => g.Record.PlayStatus == PlayStatus.Playing);
        var unplayedCount = _all.Count(g => g.Record.PlayTimeSeconds == 0 && g.Record.LastPlayedAt is null);
        var completedCount = _all.Count(g => g.Record.PlayStatus == PlayStatus.Completed);
        var favCount = _all.Count(g => g.Record.IsFavorite);

        void RegisterShelf(string label, bool active, Action action)
        {
            if (active)
                _activeShelfIndex = _shelfCycleActions.Count;
            _shelfCycleActions.Add(action);
            AddShelfPill(label, active, action);
        }

        RegisterShelf($"全部 ({_all.Count})", _activeBuiltIn == BuiltInShelf.All && _tagFilter is null, () =>
        {
            ClearShelfFilters();
            ApplyFilter();
        });
        RegisterShelf($"正在玩 ({playingCount})", _activeBuiltIn == BuiltInShelf.Playing, () =>
        {
            ClearShelfFilters();
            _activeBuiltIn = BuiltInShelf.Playing;
            _statusFilter = PlayStatus.Playing;
            ApplyFilter();
        });
        RegisterShelf($"吃灰未玩 ({unplayedCount})", _activeBuiltIn == BuiltInShelf.Unplayed, () =>
        {
            ClearShelfFilters();
            _activeBuiltIn = BuiltInShelf.Unplayed;
            _unplayedOnly = true;
            ApplyFilter();
        });
        RegisterShelf($"已通关 ({completedCount})", _activeBuiltIn == BuiltInShelf.Completed, () =>
        {
            ClearShelfFilters();
            _activeBuiltIn = BuiltInShelf.Completed;
            _statusFilter = PlayStatus.Completed;
            ApplyFilter();
        });
        RegisterShelf($"收藏 ({favCount})", _activeBuiltIn == BuiltInShelf.Favorites, () =>
        {
            ClearShelfFilters();
            _activeBuiltIn = BuiltInShelf.Favorites;
            _favoritesOnly = true;
            ApplyFilter();
        });

        foreach (var shelf in _customShelves)
        {
            var captured = shelf;
            var active = _activeBuiltIn == BuiltInShelf.Custom && _activeCustomShelfId == captured.Id;
            if (active)
                _activeShelfIndex = _shelfCycleActions.Count;
            Action run = () => ApplyCustomShelf(captured);
            _shelfCycleActions.Add(run);
            var btn = AddShelfPill($"★ {captured.Name}", active, run);
            var menu = new MenuFlyout();
            menu.Items.Add(Item("删除此货架", "\uE74D", () =>
            {
                App.Library.DeleteSmartShelf(captured.Id);
                _customShelves.RemoveAll(s => s.Id == captured.Id);
                if (_activeCustomShelfId == captured.Id)
                    ClearShelfFilters();
                ApplyFilter();
            }));
            btn.ContextFlyout = menu;
        }

        if (!string.IsNullOrWhiteSpace(_tagFilter))
        {
            AddShelfPill($"标签: {_tagFilter}  ×", active: true, () =>
            {
                _tagFilter = null;
                ApplyFilter();
            });
        }

        if (HasCustomFilterActive)
        {
            var saveBtn = new Button
            {
                Content = "+ 存为智能货架",
                Style = (Style)Application.Current.Resources["QuietButton"],
                Padding = new Thickness(12, 5, 12, 5),
                FontSize = 12,
                Foreground = (Brush)Application.Current.Resources["AccentBrush"],
            };
            saveBtn.Click += async (_, _) => await SaveCurrentAsSmartShelfAsync();
            ShelvesBar.Children.Add(saveBtn);
        }
    }

    private Button AddShelfPill(string label, bool active, Action onClick)
    {
        // Selected filters use the neutral ink surface (white focus), keeping
        // the accent reserved for primary actions like Launch. No border at
        // all: a 1px ink border blends into the ink fill at rest, then pops
        // out as a fuzzy white frame once hover darkens the fill.
        var ink = (Brush)Application.Current.Resources["InkBrush"];
        var onInk = (Brush)Application.Current.Resources["OnAccentBrush"];
        var btn = new Button
        {
            Content = label,
            Style = (Style)Application.Current.Resources["QuietButton"],
            Padding = new Thickness(12, 5, 12, 5),
            FontSize = 12,
            CornerRadius = new CornerRadius(14),
            Background = active ? ink : (Brush)Application.Current.Resources["PanelElevatedBrush"],
            Foreground = active ? onInk : ink,
            BorderBrush = new SolidColorBrush(Color.FromArgb(0, 0, 0, 0)),
            BorderThickness = new Thickness(0),
        };
        if (active)
        {
            // The template hover darkens the fill under the dark active
            // foreground; lift the text to ink while hovered, restore after.
            btn.PointerEntered += (_, _) => btn.Foreground = ink;
            btn.PointerExited += (_, _) => btn.Foreground = onInk;
        }

        btn.Click += (_, _) => onClick();
        ShelvesBar.Children.Add(btn);
        return btn;
    }

    private void ClearShelfFilters()
    {
        _activeBuiltIn = BuiltInShelf.All;
        _activeCustomShelfId = null;
        _favoritesOnly = false;
        _unplayedOnly = false;
        _statusFilter = null;
        _tagFilter = null;
    }

    private void ApplyCustomShelf(SmartShelfRecord shelf)
    {
        _suspend = true;
        ClearShelfFilters();
        _activeBuiltIn = BuiltInShelf.Custom;
        _activeCustomShelfId = shelf.Id;
        SearchBox.Text = shelf.Query ?? "";
        _favoritesOnly = shelf.FavoritesOnly;
        _unplayedOnly = shelf.UnplayedOnly;
        _statusFilter = shelf.PlayStatus;
        _tagFilter = shelf.Tag;
        FilterPlatformBox.SelectedItem = Labels.PlatformFilters.FirstOrDefault(p => p.Platform == shelf.Platform) ?? Labels.PlatformFilters[0];
        var genreItems = FilterGenreBox.ItemsSource as IEnumerable<GenreFilter>;
        FilterGenreBox.SelectedItem = genreItems?.FirstOrDefault(g => g.Genre == shelf.Genre) ?? genreItems?.FirstOrDefault();
        _suspend = false;
        ApplyFilter();
    }

    private bool HasCustomFilterActive =>
        _activeBuiltIn != BuiltInShelf.Custom && (
            !string.IsNullOrWhiteSpace(SearchBox.Text)
            || FilterPlatformBox.SelectedItem is PlatformFilter { Platform: not null }
            || FilterGenreBox.SelectedItem is GenreFilter { Genre: not null }
            || !string.IsNullOrWhiteSpace(_tagFilter)
            || (_statusFilter is not null && _activeBuiltIn == BuiltInShelf.All));

    private async Task SaveCurrentAsSmartShelfAsync()
    {
        var box = new TextBox { PlaceholderText = "例如：我的肉鸽短局" };
        var dialog = new ContentDialog
        {
            Title = "保存为智能货架",
            Content = box,
            PrimaryButtonText = "保存",
            CloseButtonText = "取消",
            DefaultButton = ContentDialogButton.Primary,
            XamlRoot = XamlRoot,
        };
        if (await dialog.ShowAsync() != ContentDialogResult.Primary)
            return;
        var name = box.Text.Trim();
        if (name.Length == 0)
            return;

        var shelf = new SmartShelfRecord
        {
            Id = Guid.NewGuid(),
            Name = name,
            Query = string.IsNullOrWhiteSpace(SearchBox.Text) ? null : SearchBox.Text.Trim(),
            Platform = (FilterPlatformBox.SelectedItem as PlatformFilter)?.Platform,
            Genre = (FilterGenreBox.SelectedItem as GenreFilter)?.Genre,
            PlayStatus = _statusFilter,
            Tag = _tagFilter,
            FavoritesOnly = _favoritesOnly,
            UnplayedOnly = _unplayedOnly,
            SortOrder = _customShelves.Count,
        };
        App.Library.SaveSmartShelf(shelf);
        _customShelves.Add(shelf);
        _activeBuiltIn = BuiltInShelf.Custom;
        _activeCustomShelfId = shelf.Id;
        RebuildShelvesBar();
    }

    // ---- Crossfade Backdrop & Dynamic Ambient Glow ----

    private void SetBackdrop(GameItemViewModel vm)
    {
        var source = vm.Hero ?? (vm.CoverStretch == Stretch.UniformToFill ? vm.Cover : null);
        if (!ReferenceEquals(_currentBackdrop, source))
        {
            BackdropBack.Source = _currentBackdrop;
            BackdropBack.Opacity = _currentBackdrop is null ? 0 : 0.3;
            _currentBackdrop = source;

            BackdropFront.Source = source;
            BackdropFront.Opacity = 0;

            var board = new Storyboard();
            var duration = new Duration(TimeSpan.FromMilliseconds(320));
            var ease = new CubicEase { EasingMode = EasingMode.EaseOut };

            var fadeOut = new DoubleAnimation { To = 0, Duration = duration, EasingFunction = ease };
            Storyboard.SetTarget(fadeOut, BackdropBack);
            Storyboard.SetTargetProperty(fadeOut, "Opacity");
            board.Children.Add(fadeOut);

            if (source is not null)
            {
                var fadeIn = new DoubleAnimation { From = 0, To = 0.3, Duration = duration, EasingFunction = ease };
                Storyboard.SetTarget(fadeIn, BackdropFront);
                Storyboard.SetTargetProperty(fadeIn, "Opacity");
                board.Children.Add(fadeIn);
            }

            board.Begin();
        }

        UpdateAmbientColor(vm.Record.HeroPath ?? vm.Record.CoverPath);
    }

    private void UpdateAmbientColor(string? imagePath)
    {
        _accentCts?.Cancel();
        _accentCts = new CancellationTokenSource();
        var token = _accentCts.Token;

        _ = Task.Run(async () =>
        {
            var color = await AccentColorExtractor.ExtractAsync(imagePath);
            if (token.IsCancellationRequested)
                return;
            DispatcherQueue.TryEnqueue(() =>
            {
                if (!token.IsCancellationRequested)
                {
                    AmbientGlowStop.Color = color;
                    ThemeService.Current?.SetFollowAccent(color);
                }
            });
        }, token);
    }

    private void OnThemeChanged() => RefreshThemeSurfaces();

    /// <summary>Repaints the code-built surfaces and gradient stops after a skin change.
    /// XAML surfaces update themselves because their brushes are mutated in place.</summary>
    private void RefreshThemeSurfaces()
    {
        var theme = ThemeService.Current;
        if (theme is null)
            return;

        var bg = theme.GetColor("Bg");
        GlowFadeStop.Color = ColorUtil.WithAlpha(bg, 0);
        HallFadeTopStop.Color = ColorUtil.WithAlpha(bg, 0x59);
        HallFadeBottomStop.Color = ColorUtil.WithAlpha(bg, 0xF2);
        HallFadeLeftStop.Color = ColorUtil.WithAlpha(bg, 0xD9);
        HallFadeMidStop.Color = ColorUtil.WithAlpha(bg, 0x59);
        HallGlowEllipse.Opacity = 0.3 * theme.Settings.GlowIntensity;
        switch (theme.ActiveSkin.Glow)
        {
            case "wide":
                HallGlowEllipse.Width = 1500;
                HallGlowEllipse.Height = 520;
                HallGlowEllipse.HorizontalAlignment = HorizontalAlignment.Left;
                HallGlowEllipse.VerticalAlignment = VerticalAlignment.Top;
                HallGlowEllipse.Margin = new Thickness(-320, -180, 0, 0);
                break;
            case "lower":
                HallGlowEllipse.Width = 820;
                HallGlowEllipse.Height = 820;
                HallGlowEllipse.HorizontalAlignment = HorizontalAlignment.Right;
                HallGlowEllipse.VerticalAlignment = VerticalAlignment.Bottom;
                HallGlowEllipse.Margin = new Thickness(0, 0, -260, -220);
                break;
            default:
                HallGlowEllipse.Width = 780;
                HallGlowEllipse.Height = 780;
                HallGlowEllipse.HorizontalAlignment = HorizontalAlignment.Left;
                HallGlowEllipse.VerticalAlignment = VerticalAlignment.Top;
                HallGlowEllipse.Margin = new Thickness(-200, -260, 0, 0);
                break;
        }

        // Hero text sits on artwork: in a light skin the theme-default dark text
        // would sink into dark key art, so pin it to the always-light cover ink.
        if (theme.IsLight)
        {
            HeroTitle.Foreground = ThemeService.BrushOf("OnCoverBrush");
            HeroMeta.Foreground = ThemeService.BrushOf("OnCoverBrush");
            HeroSummary.Foreground = ThemeService.BrushOf("OnCoverBrush");
        }
        else
        {
            HeroTitle.Foreground = ThemeService.BrushOf("InkBrush");
            HeroMeta.Foreground = ThemeService.BrushOf("MuteBrush");
            HeroSummary.Foreground = ThemeService.BrushOf("InkBrush");
        }

        RebuildShelvesBar();
        BuildSuggestedTags();
        RebuildRandomScopes();
        if (Current is { } vm)
        {
            RebuildHeroBadges(vm);
            PaintHeroNote(vm);
            RebuildDetailTags(vm);
        }

        if (DetailPane.Visibility == Visibility.Visible)
            SelectDetailTab(_detailTab);
    }

    private void ShowHero(GameItemViewModel vm)
    {
        CloseHeroNoteEditor();

        // Official Steam Logo vs Fallback Text Title
        if (vm.HasLogo)
        {
            HeroLogo.Source = vm.Logo;
            HeroLogo.Visibility = Visibility.Visible;
            HeroTitle.Visibility = Visibility.Collapsed;
        }
        else
        {
            HeroLogo.Source = null;
            HeroLogo.Visibility = Visibility.Collapsed;
            HeroTitle.Text = vm.Title;
            HeroTitle.Visibility = Visibility.Visible;
        }

        HeroMeta.Text = vm.HeroSubtitle;
        FavoriteButton.Content = vm.Record.IsFavorite ? "★ 已收藏" : "☆ 收藏";
        StatusQuickButton.Content = vm.Record.PlayStatus == PlayStatus.None
            ? "状态：未标记"
            : $"状态：{Labels.PlayStatusName(vm.Record.PlayStatus)}";
        PaintLaunch(vm);
        MoreLaunchButton.Visibility = vm.MoreLaunchVisibility;
        HeroSummary.Text = vm.Summary ?? "";
        HeroSummary.Visibility = vm.SummaryVisibility;
        RebuildHeroBadges(vm);
        PaintHeroNote(vm);
        SetBackdrop(vm);
        Fade();
        App.Music.PreviewGame(vm.Record);
    }

    private void RebuildHeroBadges(GameItemViewModel vm)
    {
        HeroBadgesPanel.Children.Clear();
        if (vm.Record.PlayStatus != PlayStatus.None)
        {
            var color = Labels.PlayStatusColor(vm.Record.PlayStatus);
            var pill = new Border
            {
                Background = new SolidColorBrush(Color.FromArgb(46, color.R, color.G, color.B)),
                BorderBrush = new SolidColorBrush(Color.FromArgb(140, color.R, color.G, color.B)),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(12),
                Padding = new Thickness(10, 3, 10, 3),
                Child = new TextBlock
                {
                    Text = Labels.PlayStatusName(vm.Record.PlayStatus),
                    FontSize = 12,
                    FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                    Foreground = new SolidColorBrush(color),
                },
            };
            HeroBadgesPanel.Children.Add(pill);
        }

        foreach (var tag in vm.Record.Tags)
        {
            var captured = tag;
            var tagBtn = new Button
            {
                Content = $"# {captured}",
                Padding = new Thickness(9, 2, 9, 2),
                FontSize = 12,
                CornerRadius = new CornerRadius(12),
                Background = (Brush)Application.Current.Resources["PanelAlphaBrush"],
                BorderBrush = (Brush)Application.Current.Resources["BorderStrongBrush"],
                BorderThickness = new Thickness(1),
                Foreground = (Brush)Application.Current.Resources["InkBrush"],
            };
            HandCursor.Apply(tagBtn);
            tagBtn.Click += (_, _) =>
            {
                _tagFilter = captured;
                ApplyFilter();
            };
            HeroBadgesPanel.Children.Add(tagBtn);
        }

        HeroBadgesPanel.Visibility = HeroBadgesPanel.Children.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void PaintHeroNote(GameItemViewModel vm)
    {
        if (vm.HasProgressNote)
        {
            HeroNoteText.Text = $"上次进度：{vm.ProgressNote}";
            HeroNoteText.Foreground = (Brush)Application.Current.Resources["InkBrush"];
        }
        else
        {
            HeroNoteText.Text = "+ 记一句上次玩到哪了…";
            HeroNoteText.Foreground = (Brush)Application.Current.Resources["MuteBrush"];
        }
    }

    private void OnBeginEditHeroNote(object sender, RoutedEventArgs e)
    {
        if (Current is null)
            return;
        HeroNoteBox.Text = Current.ProgressNote ?? "";
        HeroNoteButton.Visibility = Visibility.Collapsed;
        HeroNoteEditor.Visibility = Visibility.Visible;
        HeroNoteBox.Focus(FocusState.Keyboard);
        HeroNoteBox.SelectionStart = HeroNoteBox.Text.Length;
    }

    private void OnHeroNoteKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Enter)
        {
            SaveHeroNote();
            e.Handled = true;
        }
        else if (e.Key == VirtualKey.Escape)
        {
            CloseHeroNoteEditor();
            e.Handled = true;
        }
    }

    private void OnSaveHeroNote(object sender, RoutedEventArgs e) => SaveHeroNote();

    private void OnCancelHeroNote(object sender, RoutedEventArgs e) => CloseHeroNoteEditor();

    private void SaveHeroNote()
    {
        if (Current is null)
            return;
        var note = HeroNoteBox.Text.Trim();
        App.Library.UpdateProgressNote(Current.Record.Id, note.Length == 0 ? null : note);
        var fresh = App.Library.Get(Current.Record.Id);
        if (fresh is not null)
            Current.Refresh(fresh);
        PaintHeroNote(Current);
        if (DetailPane.Visibility == Visibility.Visible)
            DetailNoteBox.Text = Current.ProgressNote ?? "";
        CloseHeroNoteEditor();
    }

    private void CloseHeroNoteEditor()
    {
        HeroNoteEditor.Visibility = Visibility.Collapsed;
        HeroNoteButton.Visibility = Visibility.Visible;
    }

    private void OnPickHeroStatus(object sender, RoutedEventArgs e)
    {
        if (Current is null)
            return;
        var menu = new MenuFlyout();
        foreach (var opt in Labels.AllPlayStatuses)
        {
            var status = opt.Status;
            var selected = Current.Record.PlayStatus == status;
            menu.Items.Add(CheckedItem(opt.Name, selected, () => SetPlayStatus(Current, status)));
        }

        menu.ShowAt(StatusQuickButton);
    }

    private void SetPlayStatus(GameItemViewModel vm, PlayStatus status)
    {
        App.Library.UpdatePlayStatus(vm.Record.Id, status);
        var fresh = App.Library.Get(vm.Record.Id);
        if (fresh is not null)
            vm.Refresh(fresh);
        RebuildShelvesBar();
        if (_statusFilter is { } filtered && status != filtered)
            ApplyFilter();
        else if (ReferenceEquals(Current, vm))
            ShowHero(vm);
        if (DetailPane.Visibility == Visibility.Visible && ReferenceEquals(Current, vm))
            PopulateDetail(vm);
    }

    private void Fade()
    {
        HeroPanel.Opacity = 0.45;
        var animation = new DoubleAnimation
        {
            From = 0.45,
            To = 1,
            Duration = new Duration(TimeSpan.FromMilliseconds(220)),
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
        };
        Storyboard.SetTarget(animation, HeroPanel);
        Storyboard.SetTargetProperty(animation, "Opacity");
        var board = new Storyboard();
        board.Children.Add(animation);
        board.Begin();
    }

    private void OnFilmstripChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suspend)
            return;
        if (Filmstrip.SelectedItem is GameItemViewModel vm)
            SelectGame(vm, scrollFilmstrip: false);
    }

    private void OnSearchChanged(object sender, TextChangedEventArgs e) => ApplyFilter();

    private void OnFilterChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suspend || SearchBox is null || FilterGenreBox.SelectedItem is null || FilterPlatformBox.SelectedItem is null)
            return;
        UpdateFilterBadge();
        ApplyFilter();
    }

    private void UpdateFilterBadge()
    {
        var count = 0;
        if (FilterPlatformBox.SelectedItem is PlatformFilter { Platform: not null })
            count++;
        if (FilterGenreBox.SelectedItem is GenreFilter { Genre: not null })
            count++;
        if (SortBox.SelectedItem is SortOption sort && sort.Sort != GameSort.Recent)
            count++;
        FilterBadgeBorder.Visibility = count > 0 ? Visibility.Visible : Visibility.Collapsed;
        FilterBadgeText.Text = count.ToString();
        FilterSummaryText.Text = count == 0
            ? "当前显示全部游戏。"
            : $"已启用 {count} 项筛选或排序条件。";
    }

    private bool CanReorder =>
        !_favoritesOnly
        && !_unplayedOnly
        && _statusFilter is null
        && string.IsNullOrWhiteSpace(_tagFilter)
        && string.IsNullOrWhiteSpace(SearchBox.Text)
        && FilterPlatformBox.SelectedItem is PlatformFilter { Platform: null }
        && FilterGenreBox.SelectedItem is GenreFilter { Genre: null };

    private bool IsFiltering => !CanReorder;

    private void RebuildContinue()
    {
        // The hall hero already spotlights the selected/recent game and the
        // filmstrip below carries the same titles with play buttons: the
        // separate continue strip duplicated that focus and crowded the
        // covers out of the viewport. Keep the data path, hide the strip.
        ContinuePanel.Visibility = Visibility.Collapsed;
        if (_bigPicture || IsFiltering || _all.Count == 0)
        {
            return;
        }

        var recent = _all
            .Where(item => item.Record.LastPlayedAt is not null)
            .OrderByDescending(item => item.Record.LastPlayedAt)
            .Take(8)
            .ToList();
        foreach (var favorite in _all.Where(item => item.Record.IsFavorite).OrderBy(item => item.Title, StringComparer.CurrentCultureIgnoreCase))
        {
            if (recent.Count >= 8)
                break;
            if (!recent.Contains(favorite))
                recent.Add(favorite);
        }

        ContinuePanel.Visibility = Visibility.Collapsed;
        ContinueList.ItemsSource = recent;
    }

    private void OnContinueClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is GameItemViewModel vm)
            Open(vm);
    }

    private void OnContinueDoubleTapped(object sender, DoubleTappedRoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: GameItemViewModel vm } && vm.CanPlay)
        {
            _ = PlayOrLocate(vm);
            e.Handled = true;
        }
    }

    private void OnActivity(object? sender, LaunchActivity activity)
    {
        DispatcherQueue.TryEnqueue(() =>
        {
            var vm = _all.FirstOrDefault(item => item.Record.Id == activity.GameId);
            if (vm is null)
                return;
            var fresh = App.Library.Get(vm.Record.Id);
            if (fresh is not null)
                vm.Refresh(fresh);
            vm.State = activity.State;
            if (ReferenceEquals(Current, vm))
                ShowHero(vm);
            if (DetailPane.Visibility == Visibility.Visible && ReferenceEquals(Current, vm))
                RefreshBackupsList(vm);
            RebuildContinue();
        });
    }

    private void OnDragCompleted(ListViewBase sender, DragItemsCompletedEventArgs e)
    {
        if (e.DropResult != DataPackageOperation.Move || !CanReorder)
            return;

        var visible = _shown.Select(item => item.Record.Id).ToList();
        var rest = _all
            .Where(item => !visible.Contains(item.Record.Id))
            .OrderBy(item => item.Record.SortOrder)
            .ThenBy(item => item.Title, StringComparer.CurrentCultureIgnoreCase)
            .Select(item => item.Record.Id);
        App.Library.UpdateSortOrders(visible.Concat(rest).ToList());
        var fresh = App.Library.ListGames().ToDictionary(game => game.Id);
        foreach (var vm in _all)
        {
            if (fresh.TryGetValue(vm.Record.Id, out var record))
                vm.Refresh(record);
        }

        _suspend = true;
        SortBox.SelectedItem = Labels.Sorts.First(option => option.Sort == GameSort.Custom);
        _suspend = false;
        ApplyFilter();
    }

    private void RefreshGenreFilters()
    {
        var selected = (FilterGenreBox.SelectedItem as GenreFilter)?.Genre;
        var counts = _all
            .GroupBy(item => item.Record.Genre)
            .ToDictionary(group => group.Key, group => group.Count());
        var filters = new List<GenreFilter> { new(null, $"全部类型 ({_all.Count})") };
        foreach (var option in Labels.AllGenres)
        {
            counts.TryGetValue(option.Genre, out var count);
            filters.Add(new(option.Genre, $"{option.Name} ({count})"));
        }

        _suspend = true;
        FilterGenreBox.ItemsSource = filters;
        FilterGenreBox.SelectedItem = filters.FirstOrDefault(filter => Nullable.Equals(filter.Genre, selected)) ?? filters[0];
        _suspend = false;
    }

    // ---- Context Menu ----

    public void ShowGameMenu(GameItemViewModel vm, FrameworkElement anchor)
    {
        var menu = new MenuFlyout();
        menu.Items.Add(Item(vm.LaunchLabel, "\uE768", () => _ = PrimaryAction(vm)));
        menu.Items.Add(Item("详情与设置", "\uE70F", () => OpenDetail(vm)));
        menu.Items.Add(new MenuFlyoutSeparator());
        menu.Items.Add(StatusSubMenu(vm));
        menu.Items.Add(Item("重命名", "\uE8AC", () => _ = RenameGame(vm)));
        menu.Items.Add(FolderMenu(vm));
        menu.Items.Add(new MenuFlyoutSeparator());
        menu.Items.Add(Item("打开游戏目录", "\uE838", () => _ = OpenFolder(vm)));
        menu.Items.Add(Item("在 PCGamingWiki 查找", "\uE774", () => OpenPcGamingWiki(vm)));
        menu.Items.Add(new MenuFlyoutSeparator());
        menu.Items.Add(Item("隐藏", "\uE7B3", () => _ = HideGame(vm)));
        menu.Items.Add(Item("移除", "\uE74D", () => _ = RemoveGame(vm)));
        menu.ShowAt(anchor);
    }

    private MenuFlyoutSubItem StatusSubMenu(GameItemViewModel vm)
    {
        var sub = SubItem($"标记状态 · {Labels.PlayStatusName(vm.Record.PlayStatus)}", "\uE8EC");
        foreach (var opt in Labels.AllPlayStatuses)
        {
            var status = opt.Status;
            var selected = vm.Record.PlayStatus == status;
            sub.Items.Add(CheckedItem(opt.Name, selected, () => SetPlayStatus(vm, status)));
        }

        return sub;
    }

    private void OnHeroRightTapped(object sender, RightTappedRoutedEventArgs e)
    {
        if (Current is not GameItemViewModel vm)
            return;
        e.Handled = true;
        ShowGameMenu(vm, HeroPanel);
    }

    private MenuFlyoutSubItem FolderMenu(GameItemViewModel vm)
    {
        var move = SubItem("移至文件夹", "\uE8B7");
        foreach (var name in FolderNames())
        {
            var folder = name;
            var current = string.Equals(vm.Record.Folder, folder, StringComparison.OrdinalIgnoreCase);
            move.Items.Add(CheckedItem(folder, current, () => AssignFolder(vm, folder)));
        }

        if (move.Items.Count > 0)
            move.Items.Add(new MenuFlyoutSeparator());
        move.Items.Add(Item("新建文件夹…", "\uE710", () => _ = CreateFolder(vm)));
        if (!string.IsNullOrWhiteSpace(vm.Record.Folder))
            move.Items.Add(Item("移出文件夹", "\uE72B", () => AssignFolder(vm, null)));
        return move;
    }

    private IEnumerable<string> FolderNames()
        => _all
            .Select(item => item.Record.Folder)
            .Where(name => !string.IsNullOrWhiteSpace(name))
            .Select(name => name!)
            .Distinct(StringComparer.CurrentCultureIgnoreCase)
            .OrderBy(name => name, StringComparer.CurrentCultureIgnoreCase);

    private async Task RenameGame(GameItemViewModel vm)
    {
        var box = new TextBox { Text = vm.Title, SelectionStart = vm.Title.Length };
        var dialog = new ContentDialog
        {
            Title = "重命名",
            Content = box,
            PrimaryButtonText = "保存",
            CloseButtonText = "取消",
            DefaultButton = ContentDialogButton.Primary,
            XamlRoot = XamlRoot,
        };
        if (await dialog.ShowAsync() != ContentDialogResult.Primary)
            return;
        var title = box.Text.Trim();
        if (title.Length == 0)
        {
            await Alert("名称不能为空。");
            return;
        }

        App.Library.UpdateTitle(vm.Record.Id, title);
        RefreshGame(vm);
    }

    private async Task CreateFolder(GameItemViewModel vm)
    {
        var box = new TextBox { PlaceholderText = "例如：角色扮演" };
        var dialog = new ContentDialog
        {
            Title = "新建文件夹",
            Content = box,
            PrimaryButtonText = "移入",
            CloseButtonText = "取消",
            DefaultButton = ContentDialogButton.Primary,
            XamlRoot = XamlRoot,
        };
        if (await dialog.ShowAsync() != ContentDialogResult.Primary)
            return;
        var name = box.Text.Trim();
        if (name.Length == 0)
        {
            await Alert("文件夹名称不能为空。");
            return;
        }

        var existing = FolderNames().FirstOrDefault(folder => folder.Equals(name, StringComparison.OrdinalIgnoreCase));
        AssignFolder(vm, existing ?? name);
    }

    private void AssignFolder(GameItemViewModel vm, string? folder)
    {
        App.Library.UpdateFolder(vm.Record.Id, folder);
        RefreshGame(vm);
    }

    private async Task OpenFolder(GameItemViewModel vm)
    {
        var path = vm.Record.InstallPath;
        if (string.IsNullOrWhiteSpace(path) || !Directory.Exists(path))
        {
            await Alert("找不到这个游戏的安装目录。");
            return;
        }

        Process.Start(new ProcessStartInfo
        {
            FileName = "explorer.exe",
            Arguments = $"\"{path}\"",
            UseShellExecute = true,
        });
    }

    private static void OpenPcGamingWiki(GameItemViewModel vm)
    {
        var query = Uri.EscapeDataString(vm.Title);
        var url = !string.IsNullOrWhiteSpace(vm.Record.PlatformAppId) && vm.Record.Platform == GamePlatform.Steam
            ? $"https://www.pcgamingwiki.com/api/appid.php?appid={Uri.EscapeDataString(vm.Record.PlatformAppId)}"
            : $"https://www.pcgamingwiki.com/w/index.php?search={query}";
        Process.Start(new ProcessStartInfo { FileName = url, UseShellExecute = true });
    }

    private void RefreshGame(GameItemViewModel vm)
    {
        var fresh = App.Library.Get(vm.Record.Id);
        if (fresh is null)
            return;
        vm.Refresh(fresh);
        ApplyFilter();
        if (ReferenceEquals(Current, vm))
        {
            ShowHero(vm);
            if (DetailPane.Visibility == Visibility.Visible)
                PopulateDetail(vm);
        }
    }

    private static MenuFlyoutItem Item(string text, string glyph, Action action)
        => new()
        {
            Text = text,
            Icon = new FontIcon { Glyph = glyph },
            Command = new RelayCommand(action),
        };

    // 子菜单同样必须带图标，否则与同级菜单项文字错位。
    private static MenuFlyoutSubItem SubItem(string text, string glyph)
        => new()
        {
            Text = text,
            Icon = new FontIcon { Glyph = glyph },
        };

    // 单选菜单项：只有当前值带勾，其余用透明勾占位以保持文字左对齐。
    private static MenuFlyoutItem CheckedItem(string text, bool selected, Action action)
        => new()
        {
            Text = text,
            Icon = new FontIcon { Glyph = "\uE73E", Opacity = selected ? 1 : 0 },
            Command = new RelayCommand(action),
        };

    private void ShowHall(object sender, RoutedEventArgs e)
    {
        _hall = true;
        Present();
    }

    private void ShowGrid(object sender, RoutedEventArgs e)
    {
        _hall = false;
        Present();
    }

    private void Open(GameItemViewModel vm)
    {
        _hall = true;
        Present();
        SelectGame(vm, scrollFilmstrip: true);
    }

    public void Reveal(Guid id, string? problem = null)
    {
        _reveal = (id, problem);
        if (IsLoaded)
            ApplyReveal();
    }

    private void ApplyReveal()
    {
        if (_reveal is not { } reveal)
            return;
        _reveal = null;
        var vm = _all.FirstOrDefault(item => item.Record.Id == reveal.Id);
        if (vm is null)
        {
            Reload();
            vm = _all.FirstOrDefault(item => item.Record.Id == reveal.Id);
            if (vm is null)
                return;
        }

        if (!_shown.Contains(vm))
        {
            _suspend = true;
            SearchBox.Text = "";
            FilterPlatformBox.SelectedIndex = 0;
            FilterGenreBox.SelectedIndex = 0;
            ClearShelfFilters();
            _suspend = false;
            ApplyFilter();
        }

        Open(vm);
        if (reveal.Problem is not null)
            _ = Alert(reveal.Problem);
    }

    private async Task PrimaryAction(GameItemViewModel vm)
    {
        if (vm.State == LaunchState.Starting)
        {
            App.Launcher.StopWaiting(vm.Record.Id);
            return;
        }

        await PlayOrLocate(vm);
    }

    private async Task PlayOrLocate(GameItemViewModel vm)
    {
        if (vm.IsRunning)
            return;
        if (vm.IsMissing)
        {
            await Locate(vm);
            return;
        }

        await Play(vm);
    }

    private async Task Locate(GameItemViewModel vm)
    {
        var picker = new FileOpenPicker();
        InitializeWithWindow.Initialize(picker, WindowNative.GetWindowHandle(App.Window));
        picker.FileTypeFilter.Add(".exe");
        var file = await picker.PickSingleFileAsync();
        if (file is null)
            return;

        var exe = file.Path;
        var work = Path.GetDirectoryName(exe);
        var install = vm.Record.InstallPath;
        if (string.IsNullOrWhiteSpace(install) || !Directory.Exists(install))
            install = work ?? exe;
        if (!App.Library.UpdateLocation(vm.Record.Id, install, exe, work))
        {
            await Alert("这个位置已经属于库里的另一个游戏。");
            return;
        }

        RefreshGame(vm);
    }

    private async Task Play(GameItemViewModel vm)
    {
        var profile = vm.Record.DefaultProfile;
        if (profile is null)
        {
            await Alert("这条游戏还没有启动方案。");
            return;
        }

        await Launch(vm, profile);
    }

    private async void OnLaunch(object sender, RoutedEventArgs e)
    {
        if (Current is not null)
            await PrimaryAction(Current);
    }

    private async void OnDetailPlay(object sender, RoutedEventArgs e)
    {
        if (Current is not null)
            await PrimaryAction(Current);
    }

    private void OnChooseProfile(object sender, RoutedEventArgs e)
    {
        if (Current is null || Current.IsRunning)
            return;
        var flyout = new MenuFlyout();
        foreach (var profile in Current.Record.Profiles)
        {
            var chosen = profile;
            var label = chosen.IsDefault ? $"{chosen.Name}  ·  默认" : chosen.Name;
            flyout.Items.Add(Item(label, "\uE768", () => _ = Launch(Current, chosen)));
        }

        flyout.ShowAt(MoreLaunchButton);
    }

    // ---- Detail Drawer & Tabs ----

    private void OnToggleDetail(object sender, RoutedEventArgs e)
    {
        if (DetailPane.Visibility == Visibility.Visible)
        {
            DetailPane.Visibility = Visibility.Collapsed;
            return;
        }

        if (Current is not null)
            OpenDetail(Current);
    }

    private void OpenDetail(GameItemViewModel vm)
    {
        SelectGame(vm, scrollFilmstrip: _hall);
        DetailPane.Visibility = Visibility.Visible;
        PopulateDetail(vm);
    }

    private void OnSelectOverviewTab(object sender, RoutedEventArgs e) => SelectDetailTab(0);
    private void OnSelectLaunchTab(object sender, RoutedEventArgs e) => SelectDetailTab(1);
    private void OnSelectSaveTab(object sender, RoutedEventArgs e) => SelectDetailTab(2);
    private void OnSelectMediaTab(object sender, RoutedEventArgs e) => SelectDetailTab(3);

    private void SelectDetailTab(int index)
    {
        _detailTab = index;
        OverviewTabPanel.Visibility = index == 0 ? Visibility.Visible : Visibility.Collapsed;
        LaunchTabPanel.Visibility = index == 1 ? Visibility.Visible : Visibility.Collapsed;
        SaveTabPanel.Visibility = index == 2 ? Visibility.Visible : Visibility.Collapsed;
        MediaTabPanel.Visibility = index == 3 ? Visibility.Visible : Visibility.Collapsed;

        TabOverviewBtn.Opacity = index == 0 ? 1 : 0.55;
        TabLaunchBtn.Opacity = index == 1 ? 1 : 0.55;
        TabSaveBtn.Opacity = index == 2 ? 1 : 0.55;
        TabMediaBtn.Opacity = index == 3 ? 1 : 0.55;

        if (index == 2 && Current is not null)
            RefreshBackupsList(Current);
        if (index == 3 && Current is not null)
            RefreshScreenshotsAsync(Current);
    }

    private void PopulateDetail(GameItemViewModel vm)
    {
        _suspend = true;
        DetailTitleText.Text = vm.Title;
        DetailSubText.Text = $"{vm.PlatformLabel} · {Labels.PlayTime(vm.Record.PlayTimeSeconds)}"
            + (string.IsNullOrWhiteSpace(vm.Record.Developer) ? "" : $" · {vm.Record.Developer}")
            + (vm.Record.ReleaseYear is { } year ? $" · {year}" : "");
        DetailStatusBox.SelectedItem = Labels.AllPlayStatuses.First(o => o.Status == vm.Record.PlayStatus);
        GameGenreBox.SelectedItem = Labels.AllGenres.First(o => o.Genre == vm.Record.Genre);
        DetailNoteBox.Text = vm.Record.ProgressNote ?? "";
        SavePathBox.Text = vm.Record.SavePath ?? "";
        AutoBackupBox.IsChecked = vm.Record.AutoBackupSaves;
        LockMetadataBox.IsChecked = vm.Record.MetadataLocked;
        PaintBgmLabel(vm.Record);

        ProfileBox.ItemsSource = null;
        ProfileBox.ItemsSource = vm.Record.Profiles;
        ProfileBox.SelectedItem = vm.Record.Profiles.FirstOrDefault(profile => profile.IsDefault) ?? vm.Record.Profiles.FirstOrDefault();
        _suspend = false;

        LoadProfileFields();
        RebuildDetailTags(vm);
        RefreshBackupsList(vm);
        if (_detailTab == 3)
            RefreshScreenshotsAsync(vm);
        SaveStatusText.Visibility = Visibility.Collapsed;
        ArtStatusText.Visibility = Visibility.Collapsed;
    }

    private void PaintBgmLabel(GameRecord record)
    {
        var track = App.Music.ResolveTrack(record);
        BgmTrackText.Text = string.IsNullOrWhiteSpace(track)
            ? "未设置专属音乐（停留展厅时静默）"
            : $"当前曲目：{Path.GetFileName(track)}";
    }

    private async void OnPickBgm(object sender, RoutedEventArgs e)
    {
        if (Current is null)
            return;
        var picker = new FileOpenPicker();
        InitializeWithWindow.Initialize(picker, WindowNative.GetWindowHandle(App.Window));
        picker.FileTypeFilter.Add(".mp3");
        picker.FileTypeFilter.Add(".wav");
        picker.FileTypeFilter.Add(".flac");
        picker.FileTypeFilter.Add(".m4a");
        picker.FileTypeFilter.Add(".ogg");
        var file = await picker.PickSingleFileAsync();
        if (file is null)
            return;

        var copied = App.Music.ImportTrack(Current.Record.Id, file.Path);
        App.Library.UpdateBgmPath(Current.Record.Id, copied);
        var fresh = App.Library.Get(Current.Record.Id);
        if (fresh is not null)
        {
            Current.Refresh(fresh);
            PaintBgmLabel(fresh);
            App.Music.PreviewGame(fresh);
        }
    }

    private void OnClearBgm(object sender, RoutedEventArgs e)
    {
        if (Current is null)
            return;
        App.Library.UpdateBgmPath(Current.Record.Id, null);
        var fresh = App.Library.Get(Current.Record.Id);
        if (fresh is not null)
        {
            Current.Refresh(fresh);
            PaintBgmLabel(fresh);
            App.Music.PreviewGame(fresh);
        }
    }

    // ---- Local Screenshot Gallery & Lightbox ----

    private async void OnPickScreenshotsDir(object sender, RoutedEventArgs e)
    {
        if (Current is null)
            return;
        var picker = new FolderPicker();
        InitializeWithWindow.Initialize(picker, WindowNative.GetWindowHandle(App.Window));
        picker.FileTypeFilter.Add("*");
        var folder = await picker.PickSingleFolderAsync();
        if (folder is null)
            return;
        App.Library.UpdateScreenshotsPath(Current.Record.Id, folder.Path);
        var fresh = App.Library.Get(Current.Record.Id);
        if (fresh is not null)
            Current.Refresh(fresh);
        RefreshScreenshotsAsync(Current);
    }

    private void OnRefreshScreenshots(object sender, RoutedEventArgs e)
    {
        if (Current is not null)
            RefreshScreenshotsAsync(Current);
    }

    private void RefreshScreenshotsAsync(GameItemViewModel vm)
    {
        _shotsCts?.Cancel();
        _shotsCts = new CancellationTokenSource();
        var token = _shotsCts.Token;
        var record = vm.Record;

        ScreenshotsGrid.Children.Clear();
        ScreenshotsGrid.RowDefinitions.Clear();
        ScreenshotsGrid.ColumnDefinitions.Clear();
        ScreenshotsSummaryText.Text = "正在发现本地截图…";
        ScreenshotsEmptyText.Visibility = Visibility.Collapsed;

        _ = Task.Run(() => ScreenshotDiscoveryService.Discover(record, maxCount: 24), token)
            .ContinueWith(task =>
            {
                if (token.IsCancellationRequested || task.IsFaulted)
                    return;
                var items = task.Result;
                DispatcherQueue.TryEnqueue(() =>
                {
                    if (token.IsCancellationRequested || !ReferenceEquals(Current, vm))
                        return;
                    _screenshots = items;
                    RenderScreenshots(items);
                });
            }, TaskScheduler.Default);
    }

    private void RenderScreenshots(IReadOnlyList<ScreenshotItem> items)
    {
        ScreenshotsGrid.Children.Clear();
        ScreenshotsGrid.RowDefinitions.Clear();
        ScreenshotsGrid.ColumnDefinitions.Clear();

        if (items.Count == 0)
        {
            ScreenshotsSummaryText.Text = "自动聚合 Steam 与系统游戏栏截图";
            ScreenshotsEmptyText.Visibility = Visibility.Visible;
            return;
        }

        ScreenshotsSummaryText.Text = $"已发现 {items.Count} 张截图 · 点击查看大图或设为展厅背景";
        ScreenshotsEmptyText.Visibility = Visibility.Collapsed;

        const int cols = 3;
        for (var c = 0; c < cols; c++)
            ScreenshotsGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var rows = (items.Count + cols - 1) / cols;
        for (var r = 0; r < rows; r++)
            ScreenshotsGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(72) });

        for (var i = 0; i < items.Count; i++)
        {
            var shot = items[i];
            var idx = i;
            var img = new Border
            {
                CornerRadius = new CornerRadius(6),
                Background = new ImageBrush
                {
                    ImageSource = new BitmapImage
                    {
                        DecodePixelWidth = 220,
                        UriSource = new Uri(Path.GetFullPath(shot.FilePath)),
                    },
                    Stretch = Stretch.UniformToFill,
                },
            };
            var btn = new Button
            {
                Content = img,
                Padding = new Thickness(0),
                BorderThickness = new Thickness(1),
                BorderBrush = (Brush)Application.Current.Resources["BorderStrongBrush"],
                CornerRadius = new CornerRadius(6),
                HorizontalAlignment = HorizontalAlignment.Stretch,
                VerticalAlignment = VerticalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                VerticalContentAlignment = VerticalAlignment.Stretch,
            };
            HandCursor.Apply(btn);
            ToolTipService.SetToolTip(btn, $"{shot.Source} · {shot.TakenAt:yyyy-MM-dd HH:mm}");
            btn.Click += (_, _) => OpenLightbox(idx);
            Grid.SetRow(btn, i / cols);
            Grid.SetColumn(btn, i % cols);
            ScreenshotsGrid.Children.Add(btn);
        }
    }

    private void OpenLightbox(int index)
    {
        if (_screenshots.Count == 0)
            return;
        _lightboxIndex = Math.Clamp(index, 0, _screenshots.Count - 1);
        ScreenshotLightbox.Visibility = Visibility.Visible;
        ShowLightboxImage();
    }

    private void CloseLightbox() => ScreenshotLightbox.Visibility = Visibility.Collapsed;

    private void StepLightbox(int delta)
    {
        if (_screenshots.Count == 0)
            return;
        _lightboxIndex = (_lightboxIndex + delta + _screenshots.Count) % _screenshots.Count;
        ShowLightboxImage();
    }

    private void ShowLightboxImage()
    {
        if (_lightboxIndex < 0 || _lightboxIndex >= _screenshots.Count)
            return;
        var shot = _screenshots[_lightboxIndex];
        LightboxTitleText.Text = $"{Current?.Title ?? "截图"}  ({_lightboxIndex + 1} / {_screenshots.Count})";
        LightboxMetaText.Text = $"{shot.Source}  ·  {shot.TakenAt:yyyy-MM-dd HH:mm}  ·  {Labels.FormatBytes(shot.SizeBytes)}";
        LightboxImage.Source = new BitmapImage
        {
            DecodePixelWidth = 1920,
            UriSource = new Uri(Path.GetFullPath(shot.FilePath)),
        };
    }

    private void OnCloseLightbox(object sender, RoutedEventArgs e) => CloseLightbox();
    private void OnLightboxPrev(object sender, RoutedEventArgs e) => StepLightbox(-1);
    private void OnLightboxNext(object sender, RoutedEventArgs e) => StepLightbox(1);

    private void OnLightboxSetHero(object sender, RoutedEventArgs e)
    {
        if (Current is null || _lightboxIndex < 0 || _lightboxIndex >= _screenshots.Count)
            return;
        var shot = _screenshots[_lightboxIndex];
        var cached = App.Metadata.ImportLocalArtwork(Current.Record.Id, shot.FilePath, "hero");
        ApplyCustomArtSlot(Current, "hero", cached);
        CloseLightbox();
    }

    private void OnLightboxSetCover(object sender, RoutedEventArgs e)
    {
        if (Current is null || _lightboxIndex < 0 || _lightboxIndex >= _screenshots.Count)
            return;
        var shot = _screenshots[_lightboxIndex];
        var cached = App.Metadata.ImportLocalArtwork(Current.Record.Id, shot.FilePath, "cover");
        ApplyCustomArtSlot(Current, "cover", cached);
        CloseLightbox();
    }

    private void OnLightboxOpenExplorer(object sender, RoutedEventArgs e)
    {
        if (_lightboxIndex < 0 || _lightboxIndex >= _screenshots.Count)
            return;
        var path = _screenshots[_lightboxIndex].FilePath;
        Process.Start(new ProcessStartInfo
        {
            FileName = "explorer.exe",
            Arguments = $"/select,\"{path}\"",
            UseShellExecute = true,
        });
    }

    private void OnDetailStatusChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suspend || Current is null || DetailStatusBox.SelectedItem is not PlayStatusOption opt)
            return;
        if (opt.Status == Current.Record.PlayStatus)
            return;
        SetPlayStatus(Current, opt.Status);
    }

    private void OnDetailNoteKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Enter)
        {
            SaveDetailNote();
            e.Handled = true;
        }
    }

    private void OnDetailNoteLostFocus(object sender, RoutedEventArgs e) => SaveDetailNote();

    private void SaveDetailNote()
    {
        if (_suspend || Current is null)
            return;
        var note = DetailNoteBox.Text.Trim();
        var currentNote = Current.Record.ProgressNote ?? "";
        if (note == currentNote)
            return;
        App.Library.UpdateProgressNote(Current.Record.Id, note.Length == 0 ? null : note);
        var fresh = App.Library.Get(Current.Record.Id);
        if (fresh is not null)
            Current.Refresh(fresh);
        PaintHeroNote(Current);
    }

    // ---- Tags Management ----

    private void BuildSuggestedTags()
    {
        var panel = new StackPanel { Spacing = 6 };
        StackPanel? row = null;
        for (var i = 0; i < Labels.SuggestedTags.Count; i++)
        {
            if (i % 5 == 0)
            {
                row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
                panel.Children.Add(row);
            }

            var tag = Labels.SuggestedTags[i];
            var btn = new Button
            {
                Content = $"+ {tag}",
                FontSize = 11,
                Padding = new Thickness(8, 3, 8, 3),
                CornerRadius = new CornerRadius(10),
                Background = (Brush)Application.Current.Resources["PanelElevatedBrush"],
                BorderBrush = (Brush)Application.Current.Resources["BorderStrongBrush"],
                BorderThickness = new Thickness(1),
                Foreground = (Brush)Application.Current.Resources["MuteBrush"],
            };
            HandCursor.Apply(btn);
            btn.Click += (_, _) => AddTagToCurrent(tag);
            row!.Children.Add(btn);
        }

        SuggestedTagsWrap.Children.Clear();
        SuggestedTagsWrap.Children.Add(panel);
    }

    private void RebuildDetailTags(GameItemViewModel vm)
    {
        var container = new StackPanel { Spacing = 6 };
        if (vm.Record.Tags.Count == 0)
        {
            container.Children.Add(new TextBlock
            {
                Text = "还没有标签，可以在下方添加。",
                FontSize = 12,
                Foreground = (Brush)Application.Current.Resources["MuteBrush"],
            });
        }
        else
        {
            StackPanel? row = null;
            for (var i = 0; i < vm.Record.Tags.Count; i++)
            {
                if (i % 3 == 0)
                {
                    row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
                    container.Children.Add(row);
                }

                var tag = vm.Record.Tags[i];
                var chip = new Button
                {
                    Content = $"# {tag}  ×",
                    FontSize = 12,
                    Padding = new Thickness(10, 4, 10, 4),
                    CornerRadius = new CornerRadius(12),
                    Background = ThemeService.Current?.AccentAlphaBrush(40) ?? new SolidColorBrush(Color.FromArgb(40, 231, 177, 90)),
                    BorderBrush = ThemeService.Current?.AccentAlphaBrush(140) ?? new SolidColorBrush(Color.FromArgb(140, 231, 177, 90)),
                    BorderThickness = new Thickness(1),
                    Foreground = (Brush)Application.Current.Resources["AccentBrush"],
                };
                HandCursor.Apply(chip);
                chip.Click += (_, _) => RemoveTagFromCurrent(tag);
                row!.Children.Add(chip);
            }
        }

        DetailTagsHost.Child = container;
    }

    private void OnNewTagKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Enter)
        {
            AddTagFromBox();
            e.Handled = true;
        }
    }

    private void OnAddTagClick(object sender, RoutedEventArgs e) => AddTagFromBox();

    private void AddTagFromBox()
    {
        var raw = NewTagBox.Text.Trim();
        if (raw.Length == 0)
            return;
        NewTagBox.Text = "";
        AddTagToCurrent(raw);
    }

    private void AddTagToCurrent(string tag)
    {
        if (Current is null)
            return;
        var next = Current.Record.Tags.ToList();
        if (next.Any(t => t.Equals(tag, StringComparison.OrdinalIgnoreCase)))
            return;
        next.Add(tag);
        App.Library.UpdateTags(Current.Record.Id, next);
        var fresh = App.Library.Get(Current.Record.Id);
        if (fresh is not null)
            Current.Refresh(fresh);
        RebuildDetailTags(Current);
        RebuildHeroBadges(Current);
    }

    private void RemoveTagFromCurrent(string tag)
    {
        if (Current is null)
            return;
        var next = Current.Record.Tags.Where(t => !t.Equals(tag, StringComparison.OrdinalIgnoreCase)).ToList();
        App.Library.UpdateTags(Current.Record.Id, next);
        var fresh = App.Library.Get(Current.Record.Id);
        if (fresh is not null)
            Current.Refresh(fresh);
        RebuildDetailTags(Current);
        RebuildHeroBadges(Current);
    }

    private void OnOpenPcGamingWiki(object sender, RoutedEventArgs e)
    {
        if (Current is not null)
            OpenPcGamingWiki(Current);
    }

    private async void OnOpenSaveFolder(object sender, RoutedEventArgs e)
    {
        if (Current is null)
            return;
        var path = Current.Record.SavePath;
        if (string.IsNullOrWhiteSpace(path))
        {
            var found = App.Saves.ResolveBackupLocations(Current.Record);
            if (found.Count > 0)
            {
                path = found[0];
            }
            else
            {
                SelectDetailTab(2);
                SaveStatusText.Text = "请先在这里指定本地存档目录或文件，或点「智能识别存档位置」。";
                SaveStatusText.Visibility = Visibility.Visible;
                return;
            }
        }

        var dir = Directory.Exists(path) ? path : Path.GetDirectoryName(path);
        if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir))
        {
            await Alert("设置的存档目录不存在。");
            return;
        }

        Process.Start(new ProcessStartInfo { FileName = "explorer.exe", Arguments = $"\"{dir}\"", UseShellExecute = true });
    }

    private async void OnRenameFromDetail(object sender, RoutedEventArgs e)
    {
        if (Current is not null)
            await RenameGame(Current);
    }

    // ---- Save Backup Time Machine ----

    private async void OnBrowseSaveFolder(object sender, RoutedEventArgs e)
    {
        var picker = new FolderPicker();
        InitializeWithWindow.Initialize(picker, WindowNative.GetWindowHandle(App.Window));
        picker.FileTypeFilter.Add("*");
        var folder = await picker.PickSingleFolderAsync();
        if (folder is null)
            return;
        SavePathBox.Text = folder.Path;
        SaveCurrentBackupConfig("已保存存档目录。");
    }

    private async void OnBrowseSaveFile(object sender, RoutedEventArgs e)
    {
        var picker = new FileOpenPicker();
        InitializeWithWindow.Initialize(picker, WindowNative.GetWindowHandle(App.Window));
        picker.FileTypeFilter.Add("*");
        var file = await picker.PickSingleFileAsync();
        if (file is null)
            return;
        SavePathBox.Text = file.Path;
        SaveCurrentBackupConfig("已保存存档文件路径。");
    }

    private void OnSaveBackupConfig(object sender, RoutedEventArgs e) => SaveCurrentBackupConfig("已更新存档路径配置。");

    private void OnAutoBackupToggled(object sender, RoutedEventArgs e) => SaveCurrentBackupConfig(AutoBackupBox.IsChecked == true ? "已开启退出自动备份。" : "已关闭退出自动备份。");

    private void OnSmartSaveLocations(object sender, RoutedEventArgs e)
    {
        if (Current is null)
            return;
        var found = App.Saves.ResolveExistingCandidates(Current.Record);
        if (found.Count == 0)
        {
            SaveStatusText.Text = "没有在已知存档位置库里找到现存的存档（常见目录与 Steam 云缓存都查过了）。请用「选文件夹 / 选单文件」手动指定一次，之后备份会记住它。";
            SaveStatusText.Visibility = Visibility.Visible;
            return;
        }

        var explicitPath = Current.Record.SavePath;
        var primary = !string.IsNullOrWhiteSpace(explicitPath) && (Directory.Exists(explicitPath) || File.Exists(explicitPath))
            ? explicitPath
            : found[0].Path;
        SavePathBox.Text = primary;
        SaveCurrentBackupConfig("");

        var lines = new List<string>
        {
            $"智能识别到 {found.Count} 个现存存档位置，备份时会一起打包（还原按各自原路径写回）：",
        };
        lines.AddRange(found.Select(item => $"· {item.Label}：{item.Path}"));
        if (!string.IsNullOrWhiteSpace(explicitPath)
            && !found.Any(item => string.Equals(item.Path, explicitPath, StringComparison.OrdinalIgnoreCase)))
            lines.Add($"· 你保存的主位置：{explicitPath}");
        SaveStatusText.Text = string.Join("\n", lines);
        SaveStatusText.Visibility = Visibility.Visible;
    }

    private void SaveCurrentBackupConfig(string message)
    {
        if (_suspend || Current is null)
            return;
        var path = SavePathBox.Text.Trim();
        var auto = AutoBackupBox.IsChecked == true;
        App.Library.UpdateSaveConfig(Current.Record.Id, path.Length == 0 ? null : path, auto);
        var fresh = App.Library.Get(Current.Record.Id);
        if (fresh is not null)
            Current.Refresh(fresh);
        SaveStatusText.Text = message;
        SaveStatusText.Visibility = Visibility.Visible;
    }

    private async void OnBackupNow(object sender, RoutedEventArgs e)
    {
        if (Current is null)
            return;
        SaveCurrentBackupConfig("");
        var noteBox = new TextBox { PlaceholderText = "可选备注，例如：打 Boss 前" };
        var dialog = new ContentDialog
        {
            Title = "立即备份存档",
            Content = noteBox,
            PrimaryButtonText = "开始备份",
            CloseButtonText = "取消",
            DefaultButton = ContentDialogButton.Primary,
            XamlRoot = XamlRoot,
        };
        if (await dialog.ShowAsync() != ContentDialogResult.Primary)
            return;

        try
        {
            var locationCount = App.Saves.ResolveBackupLocations(Current.Record).Count;
            var info = App.Saves.Backup(Current.Record, noteBox.Text);
            SaveStatusText.Text = $"已备份：{info.CreatedAt:MM-dd HH:mm}（{Labels.FormatBytes(info.SizeBytes)}）"
                + (locationCount > 1 ? $"，共 {locationCount} 个存档位置" : "");
            SaveStatusText.Visibility = Visibility.Visible;
            RefreshBackupsList(Current);
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or UnauthorizedAccessException)
        {
            await Alert(ex.Message);
        }
    }

    private void OnOpenBackupsDir(object sender, RoutedEventArgs e)
    {
        if (Current is null)
            return;
        var dir = App.Saves.GameBackupDirectory(Current.Record.Id);
        Directory.CreateDirectory(dir);
        Process.Start(new ProcessStartInfo { FileName = "explorer.exe", Arguments = $"\"{dir}\"", UseShellExecute = true });
    }

    private void RefreshBackupsList(GameItemViewModel vm)
    {
        BackupsListPanel.Children.Clear();
        var backups = App.Saves.ListBackups(vm.Record.Id);
        if (backups.Count == 0)
        {
            BackupsListPanel.Children.Add(new TextBlock
            {
                Text = "暂无历史备份。",
                FontSize = 12,
                Foreground = (Brush)Application.Current.Resources["MuteBrush"],
            });
            return;
        }

        foreach (var backup in backups.Take(8))
        {
            var captured = backup;
            var row = new Grid { ColumnSpacing = 8 };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var labelStack = new StackPanel { Spacing = 1, VerticalAlignment = VerticalAlignment.Center };
            labelStack.Children.Add(new TextBlock
            {
                Text = string.IsNullOrWhiteSpace(captured.Note)
                    ? captured.CreatedAt.ToString("yyyy-MM-dd HH:mm")
                    : $"{captured.CreatedAt:MM-dd HH:mm} · {captured.Note}",
                FontSize = 12,
                TextTrimming = TextTrimming.CharacterEllipsis,
            });
            labelStack.Children.Add(new TextBlock
            {
                Text = Labels.FormatBytes(captured.SizeBytes),
                FontSize = 11,
                Foreground = (Brush)Application.Current.Resources["MuteBrush"],
            });
            Grid.SetColumn(labelStack, 0);
            row.Children.Add(labelStack);

            var restoreBtn = new Button
            {
                Content = "还原",
                Style = (Style)Application.Current.Resources["QuietButton"],
                Padding = new Thickness(9, 4, 9, 4),
                FontSize = 11,
            };
            restoreBtn.Click += async (_, _) => await RestoreBackupAsync(vm, captured);
            Grid.SetColumn(restoreBtn, 1);
            row.Children.Add(restoreBtn);

            var deleteBtn = new Button
            {
                Content = "删",
                Style = (Style)Application.Current.Resources["QuietButton"],
                Padding = new Thickness(8, 4, 8, 4),
                FontSize = 11,
            };
            deleteBtn.Click += (_, _) =>
            {
                App.Saves.DeleteBackup(captured.FilePath);
                RefreshBackupsList(vm);
            };
            Grid.SetColumn(deleteBtn, 2);
            row.Children.Add(deleteBtn);

            BackupsListPanel.Children.Add(new Border
            {
                Background = (Brush)Application.Current.Resources["PanelBrush"],
                BorderBrush = (Brush)Application.Current.Resources["BorderSubtleBrush"],
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(10, 6, 10, 6),
                Child = row,
            });
        }
    }

    private async Task RestoreBackupAsync(GameItemViewModel vm, SaveBackupInfo backup)
    {
        var dialog = new ContentDialog
        {
            Title = "还原本地存档",
            Content = $"确定将存档回滚到 {backup.CreatedAt:yyyy-MM-dd HH:mm}？还原前会自动为当前存档拍一份安全快照。",
            PrimaryButtonText = "确认还原",
            CloseButtonText = "取消",
            XamlRoot = XamlRoot,
        };
        if (await dialog.ShowAsync() != ContentDialogResult.Primary)
            return;

        try
        {
            App.Saves.Restore(vm.Record, backup.FilePath);
            SaveStatusText.Text = "还原成功（已保留还原前安全快照）。";
            SaveStatusText.Visibility = Visibility.Visible;
            RefreshBackupsList(vm);
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or UnauthorizedAccessException)
        {
            await Alert(ex.Message);
        }
    }

    // ---- Custom Artwork & Steam Metadata Rematch ----

    private async void OnPickCover(object sender, RoutedEventArgs e) => await PickArtworkAsync("cover");
    private async void OnPickHero(object sender, RoutedEventArgs e) => await PickArtworkAsync("hero");
    private async void OnPickLogo(object sender, RoutedEventArgs e) => await PickArtworkAsync("logo");

    private async Task PickArtworkAsync(string slot)
    {
        if (Current is null)
            return;
        var picker = new FileOpenPicker();
        InitializeWithWindow.Initialize(picker, WindowNative.GetWindowHandle(App.Window));
        picker.FileTypeFilter.Add(".png");
        picker.FileTypeFilter.Add(".jpg");
        picker.FileTypeFilter.Add(".jpeg");
        picker.FileTypeFilter.Add(".webp");
        var file = await picker.PickSingleFileAsync();
        if (file is null)
            return;

        var cached = App.Metadata.ImportLocalArtwork(Current.Record.Id, file.Path, slot);
        ApplyCustomArtSlot(Current, slot, cached);
    }

    private async void OnPasteCover(object sender, RoutedEventArgs e) => await PasteArtworkAsync("cover");
    private async void OnPasteHero(object sender, RoutedEventArgs e) => await PasteArtworkAsync("hero");

    private async Task PasteArtworkAsync(string slot)
    {
        if (Current is null)
            return;

        try
        {
            var content = Clipboard.GetContent();
            if (!content.Contains(StandardDataFormats.Bitmap))
            {
                ArtStatusText.Text = "剪贴板里当前没有图片，请先复制一张图片。";
                ArtStatusText.Visibility = Visibility.Visible;
                return;
            }

            var bmpRef = await content.GetBitmapAsync();
            using var input = await bmpRef.OpenReadAsync();
            var decoder = await BitmapDecoder.CreateAsync(input);
            var pixelData = await decoder.GetPixelDataAsync();
            var bytes = pixelData.DetachPixelData();

            using var outStream = new InMemoryRandomAccessStream();
            var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, outStream);
            encoder.SetPixelData(
                decoder.BitmapPixelFormat,
                decoder.BitmapAlphaMode,
                decoder.PixelWidth,
                decoder.PixelHeight,
                decoder.DpiX,
                decoder.DpiY,
                bytes);
            await encoder.FlushAsync();

            var buffer = new byte[outStream.Size];
            outStream.Seek(0);
            await outStream.ReadAsync(buffer.AsBuffer(), (uint)buffer.Length, InputStreamOptions.None);

            var cached = App.Metadata.ImportArtworkBytes(Current.Record.Id, buffer, ".png", slot);
            ApplyCustomArtSlot(Current, slot, cached);
        }
        catch (Exception ex)
        {
            ArtStatusText.Text = $"粘贴图片失败：{ex.Message}";
            ArtStatusText.Visibility = Visibility.Visible;
        }
    }

    private void ApplyCustomArtSlot(GameItemViewModel vm, string slot, string cachedPath)
    {
        switch (slot)
        {
            case "cover":
                App.Library.UpdateCustomArtwork(vm.Record.Id, coverPath: cachedPath, setCover: true);
                break;
            case "hero":
                App.Library.UpdateCustomArtwork(vm.Record.Id, heroPath: cachedPath, setHero: true);
                break;
            case "logo":
                App.Library.UpdateCustomArtwork(vm.Record.Id, logoPath: cachedPath, setLogo: true);
                break;
        }

        // Automatically lock metadata so custom artwork won't be overwritten.
        App.Library.UpdateMetadataLock(vm.Record.Id, true);
        var fresh = App.Library.Get(vm.Record.Id);
        if (fresh is not null)
            vm.Refresh(fresh);
        LockMetadataBox.IsChecked = true;
        ShowHero(vm);
        ArtStatusText.Text = "外观已更新，并已自动锁定元数据。";
        ArtStatusText.Visibility = Visibility.Visible;
    }

    private void OnLockMetadataToggled(object sender, RoutedEventArgs e)
    {
        if (_suspend || Current is null)
            return;
        var locked = LockMetadataBox.IsChecked == true;
        App.Library.UpdateMetadataLock(Current.Record.Id, locked);
        var fresh = App.Library.Get(Current.Record.Id);
        if (fresh is not null)
            Current.Refresh(fresh);
        ArtStatusText.Text = locked ? "已锁定：自动补全将不再覆盖此游戏。" : "已解锁：允许自动补全缺失封面。";
        ArtStatusText.Visibility = Visibility.Visible;
    }

    private async void OnEnrichExternal(object sender, RoutedEventArgs e)
    {
        if (Current is null)
            return;
        var vm = Current;
        ArtStatusText.Text = "正在联网补图与资料（SteamGridDB + Wikidata/Wikipedia，免密钥；已填密钥时走官方 API）…";
        ArtStatusText.Visibility = Visibility.Visible;
        try
        {
            var updated = await App.Metadata.ApplyExternalMatchAsync(App.Library, vm.Record, CancellationToken.None);
            if (updated is not null)
            {
                vm.Refresh(updated);
                RefreshGenreFilters();
                ShowHero(vm);
                PopulateDetail(vm);
                var facts = string.IsNullOrWhiteSpace(updated.Developer) && updated.ReleaseYear is null
                    ? "没有找到可信匹配（可能是生僻冷门标题；可在「设置 → 元数据来源」填密钥启用 IGDB 官方 API 再试）。"
                    : $"完成：{updated.Developer} · {updated.ReleaseYear?.ToString() ?? "年份未知"}，封面/背景/Logo 已按可用来源补齐。";
                ArtStatusText.Text = facts;
                ArtStatusText.Visibility = Visibility.Visible;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            ArtStatusText.Text = $"补全失败：{ex.Message}";
            ArtStatusText.Visibility = Visibility.Visible;
        }
    }

    private async void OnRematchSteam(object sender, RoutedEventArgs e)
    {
        if (Current is null)
            return;
        var vm = Current;

        var searchBox = new TextBox { Text = vm.Title, PlaceholderText = "输入中文或英文游戏名搜索 Steam…" };
        var searchBtn = new Button { Content = "搜索", Style = (Style)Application.Current.Resources["PrimaryButton"] };
        var statusLine = new TextBlock { Text = "输入关键词后点击搜索。", FontSize = 12, Foreground = (Brush)Application.Current.Resources["MuteBrush"] };
        var list = new ListView { Height = 260, SelectionMode = ListViewSelectionMode.Single };

        var topRow = new Grid { ColumnSpacing = 8 };
        topRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        topRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(searchBox, 0);
        Grid.SetColumn(searchBtn, 1);
        topRow.Children.Add(searchBox);
        topRow.Children.Add(searchBtn);

        var body = new StackPanel { Spacing = 10, Width = 440 };
        body.Children.Add(topRow);
        body.Children.Add(statusLine);
        body.Children.Add(list);

        List<SteamCandidate> candidates = [];
        async Task DoSearch()
        {
            statusLine.Text = "正在搜索 Steam 商店…";
            list.Items.Clear();
            candidates = (await App.Metadata.SearchCandidatesAsync(searchBox.Text, CancellationToken.None)).ToList();
            if (candidates.Count == 0)
            {
                statusLine.Text = "没有找到匹配项，试试英文原名。";
                return;
            }

            statusLine.Text = $"找到 {candidates.Count} 条候选，选择一条后点击应用。";
            foreach (var c in candidates)
                list.Items.Add($"{c.Name}   (AppID: {c.AppId})");
            list.SelectedIndex = 0;
        }

        searchBtn.Click += async (_, _) => await DoSearch();
        searchBox.KeyDown += async (_, args) =>
        {
            if (args.Key == VirtualKey.Enter)
                await DoSearch();
        };

        var dialog = new ContentDialog
        {
            Title = "从 Steam 重新匹配元数据",
            Content = body,
            PrimaryButtonText = "应用选中项",
            CloseButtonText = "取消",
            DefaultButton = ContentDialogButton.Primary,
            XamlRoot = XamlRoot,
        };

        _ = DoSearch();
        if (await dialog.ShowAsync() != ContentDialogResult.Primary)
            return;
        if (list.SelectedIndex < 0 || list.SelectedIndex >= candidates.Count)
            return;

        var chosen = candidates[list.SelectedIndex];
        ArtStatusText.Text = $"正在拉取「{chosen.Name}」的封面、背景与 Logo…";
        ArtStatusText.Visibility = Visibility.Visible;

        var updated = await App.Metadata.ApplyMatchAsync(App.Library, vm.Record, chosen.AppId, CancellationToken.None);
        if (updated is not null)
        {
            vm.Refresh(updated);
            RefreshGenreFilters();
            ShowHero(vm);
            PopulateDetail(vm);
            ArtStatusText.Text = $"已成功匹配「{chosen.Name}」！";
            ArtStatusText.Visibility = Visibility.Visible;
        }
    }

    // ---- "今天玩什么" Random Picker ----

    private void OnOpenRandom(object sender, RoutedEventArgs e) => OpenRandomPicker();

    private void OnCloseRandom(object sender, RoutedEventArgs e) => CloseRandomOverlay();

    private void CloseRandomOverlay()
    {
        _randomCts?.Cancel();
        RandomOverlay.Visibility = Visibility.Collapsed;
    }

    private void RebuildRandomScopes()
    {
        RandomScopesPanel.Children.Clear();
        (RandomScope Scope, string Label)[] scopes =
        [
            (RandomScope.AllPlayable, "全部可玩"),
            (RandomScope.Unplayed, "吃灰未玩"),
            (RandomScope.Playing, "正在攻略"),
            (RandomScope.Favorites, "我的收藏"),
            (RandomScope.CurrentView, "当前筛选"),
        ];

        var ink = (Brush)Application.Current.Resources["InkBrush"];
        foreach (var (scope, label) in scopes)
        {
            var captured = scope;
            var active = _randomScope == captured;
            var onInk = (Brush)Application.Current.Resources["OnAccentBrush"];
            var btn = new Button
            {
                Content = label,
                Style = (Style)Application.Current.Resources["QuietButton"],
                Padding = new Thickness(11, 5, 11, 5),
                FontSize = 12,
                CornerRadius = new CornerRadius(14),
                Background = active ? ink : (Brush)Application.Current.Resources["PanelElevatedBrush"],
                Foreground = active ? onInk : ink,
                BorderBrush = new SolidColorBrush(Color.FromArgb(0, 0, 0, 0)),
                BorderThickness = new Thickness(0),
            };
            if (active)
            {
                btn.PointerEntered += (_, _) => btn.Foreground = ink;
                btn.PointerExited += (_, _) => btn.Foreground = onInk;
            }
            btn.Click += (_, _) =>
            {
                _randomScope = captured;
                RebuildRandomScopes();
                _ = SpinRandomAsync();
            };
            RandomScopesPanel.Children.Add(btn);
        }
    }

    private List<GameItemViewModel> RandomPool()
    {
        IEnumerable<GameItemViewModel> source = _randomScope switch
        {
            RandomScope.Unplayed => _all.Where(g => !g.IsMissing && g.Record.PlayTimeSeconds == 0 && g.Record.LastPlayedAt is null),
            RandomScope.Playing => _all.Where(g => !g.IsMissing && g.Record.PlayStatus == PlayStatus.Playing),
            RandomScope.Favorites => _all.Where(g => !g.IsMissing && g.Record.IsFavorite),
            RandomScope.CurrentView => _shown.Where(g => !g.IsMissing),
            _ => _all.Where(g => !g.IsMissing),
        };
        return source.ToList();
    }

    private async void OnSpinRandom(object sender, RoutedEventArgs e) => await SpinRandomAsync();

    private async Task SpinRandomAsync()
    {
        _randomCts?.Cancel();
        _randomCts = new CancellationTokenSource();
        var token = _randomCts.Token;

        var pool = RandomPool();
        if (pool.Count == 0)
        {
            _randomPicked = null;
            RandomCoverBrush.ImageSource = null;
            RandomPickedTitle.Text = "这个范围里还没有可选游戏";
            RandomPickedMeta.Text = "换一个范围试试看。";
            RandomPickedNote.Visibility = Visibility.Collapsed;
            RandomPlayButton.IsEnabled = false;
            RandomRevealButton.IsEnabled = false;
            return;
        }

        RandomPlayButton.IsEnabled = false;
        RandomRevealButton.IsEnabled = false;
        RandomSpinButton.IsEnabled = false;

        var steps = pool.Count == 1 ? 1 : 13;
        GameItemViewModel winner = pool[_rng.Next(pool.Count)];
        if (pool.Count > 1 && ReferenceEquals(winner, _randomPicked))
            winner = pool[(pool.IndexOf(winner) + 1 + _rng.Next(pool.Count - 1)) % pool.Count];

        try
        {
            for (var i = 0; i < steps; i++)
            {
                token.ThrowIfCancellationRequested();
                var preview = i == steps - 1 ? winner : pool[_rng.Next(pool.Count)];
                ShowRandomCard(preview, final: i == steps - 1);
                if (i < steps - 1)
                {
                    var delay = 40 + i * i * 2;
                    await Task.Delay(delay, token);
                }
            }

            _randomPicked = winner;
            RandomPlayButton.IsEnabled = true;
            RandomRevealButton.IsEnabled = true;
        }
        catch (OperationCanceledException)
        {
        }
        finally
        {
            RandomSpinButton.IsEnabled = true;
        }
    }

    private void ShowRandomCard(GameItemViewModel vm, bool final)
    {
        RandomCoverPlaceholder.Background = vm.Placeholder;
        RandomCoverBrush.ImageSource = vm.Cover;
        RandomPickedTitle.Text = vm.Title;
        RandomPickedMeta.Text = $"{vm.PlatformLabel} · {vm.GenreLabel} · {Labels.PlayTime(vm.Record.PlayTimeSeconds)}";
        if (final && vm.HasProgressNote)
        {
            RandomPickedNote.Text = $"上次进度：{vm.ProgressNote}";
            RandomPickedNote.Visibility = Visibility.Visible;
        }
        else
        {
            RandomPickedNote.Visibility = Visibility.Collapsed;
        }
    }

    private void OnRevealRandom(object sender, RoutedEventArgs e)
    {
        if (_randomPicked is null)
            return;
        var id = _randomPicked.Record.Id;
        CloseRandomOverlay();
        Reveal(id);
    }

    private async void OnPlayRandom(object sender, RoutedEventArgs e)
    {
        if (_randomPicked is null)
            return;
        var vm = _randomPicked;
        CloseRandomOverlay();
        await PlayOrLocate(vm);
    }

    // ---- Launch / Favorite / Hide / Delete / Profiles ----

    private async Task Launch(GameItemViewModel vm, LaunchProfileRecord profile)
    {
        try
        {
            App.Launcher.Launch(vm.Record, profile);
            var fresh = App.Library.Get(vm.Record.Id);
            if (fresh is not null)
                vm.Refresh(fresh);
            if (ReferenceEquals(Current, vm))
                ShowHero(vm);
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or IOException)
        {
            await Alert(ex.Message);
        }
    }

    private void OnFavorite(object sender, RoutedEventArgs e)
    {
        if (Current is null)
            return;
        var favorite = !Current.Record.IsFavorite;
        App.Library.UpdateFavorite(Current.Record.Id, favorite);
        var fresh = App.Library.Get(Current.Record.Id);
        if (fresh is not null)
            Current.Refresh(fresh);
        FavoriteButton.Content = favorite ? "★ 已收藏" : "☆ 收藏";
        RebuildShelvesBar();
    }

    private async void OnOpenFolder(object sender, RoutedEventArgs e)
    {
        if (Current is not null)
            await OpenFolder(Current);
    }

    private async void OnHide(object sender, RoutedEventArgs e)
    {
        if (Current is not null)
            await HideGame(Current);
    }

    private async Task HideGame(GameItemViewModel vm)
    {
        var dialog = new ContentDialog
        {
            Title = "隐藏游戏",
            Content = $"隐藏「{vm.Title}」后，它不会出现在库里，重新扫描也不会再加回来。可以在扫描页恢复。",
            PrimaryButtonText = "隐藏",
            CloseButtonText = "取消",
            XamlRoot = XamlRoot,
        };
        if (await dialog.ShowAsync() != ContentDialogResult.Primary)
            return;
        App.Library.UpdateHidden(vm.Record.Id, true);
        DetailPane.Visibility = Visibility.Collapsed;
        Reload();
    }

    private async void OnDelete(object sender, RoutedEventArgs e)
    {
        if (Current is not null)
            await RemoveGame(Current);
    }

    private async Task RemoveGame(GameItemViewModel vm)
    {
        var dialog = new ContentDialog
        {
            Title = "从游戏库移除",
            Content = $"移除「{vm.Title}」？磁盘上的游戏文件会留着。",
            PrimaryButtonText = "移除",
            CloseButtonText = "取消",
            XamlRoot = XamlRoot,
        };
        if (await dialog.ShowAsync() != ContentDialogResult.Primary)
            return;
        App.Library.DeleteGame(vm.Record.Id);
        DetailPane.Visibility = Visibility.Collapsed;
        Reload();
    }

    private void OnGenreChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suspend || Current is null || GameGenreBox.SelectedItem is not GenreOption option)
            return;
        if (option.Genre == Current.Record.Genre)
            return;
        App.Library.UpdateGenre(Current.Record.Id, option.Genre);
        var fresh = App.Library.Get(Current.Record.Id);
        if (fresh is not null)
            Current.Refresh(fresh);
        HeroMeta.Text = Current.HeroSubtitle;
        RefreshGenreFilters();
        if (FilterGenreBox.SelectedItem is GenreFilter { Genre: { } filtered } && filtered != option.Genre)
            ApplyFilter();
    }

    private void OnProfileChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suspend)
            return;
        LoadProfileFields();
    }

    private void LoadProfileFields()
    {
        if (ProfileBox.SelectedItem is not LaunchProfileRecord profile || Current is null)
        {
            LaunchPreview.Text = "";
            return;
        }

        _suspend = true;
        ProfileNameBox.Text = profile.Name;
        KindBox.SelectedItem = Labels.LaunchKinds.First(option => option.Kind == profile.Kind);
        ArgsBox.Text = profile.Arguments;
        ExeBox.Text = profile.ExecutablePath ?? Current.Record.ExecutablePath ?? "";
        WorkBox.Text = profile.WorkingDirectory ?? Current.Record.WorkingDirectory ?? Current.Record.InstallPath;
        PreLaunchBox.Text = profile.PreLaunchCommand ?? "";
        PostExitBox.Text = profile.PostExitCommand ?? "";
        DefaultBox.IsChecked = profile.IsDefault;
        LaunchPreview.Text = PlatformLaunch.Describe(Current.Record, profile);
        _suspend = false;
    }

    private void OnSaveProfile(object sender, RoutedEventArgs e) => SaveProfileFields(showSaved: true);

    private LaunchProfileRecord? SaveProfileFields(bool showSaved)
    {
        if (Current is null || ProfileBox.SelectedItem is not LaunchProfileRecord profile)
            return null;
        profile.Name = string.IsNullOrWhiteSpace(ProfileNameBox.Text) ? "启动方案" : ProfileNameBox.Text.Trim();
        profile.Kind = KindBox.SelectedItem is KindOption kind ? kind.Kind : LaunchKind.Executable;
        profile.Arguments = ArgsBox.Text.Trim();
        profile.ExecutablePath = string.IsNullOrWhiteSpace(ExeBox.Text) ? null : ExeBox.Text.Trim();
        profile.WorkingDirectory = string.IsNullOrWhiteSpace(WorkBox.Text) ? null : WorkBox.Text.Trim();
        profile.PreLaunchCommand = string.IsNullOrWhiteSpace(PreLaunchBox.Text) ? null : PreLaunchBox.Text.Trim();
        profile.PostExitCommand = string.IsNullOrWhiteSpace(PostExitBox.Text) ? null : PostExitBox.Text.Trim();
        profile.IsDefault = DefaultBox.IsChecked == true || Current.Record.Profiles.Count == 1;
        App.Library.UpdateProfile(profile);
        var fresh = App.Library.Get(Current.Record.Id);
        if (fresh is not null)
        {
            Current.Refresh(fresh);
            _suspend = true;
            ProfileBox.ItemsSource = null;
            ProfileBox.ItemsSource = Current.Record.Profiles;
            ProfileBox.SelectedItem = Current.Record.Profiles.FirstOrDefault(item => item.Id == profile.Id);
            _suspend = false;
            LoadProfileFields();
        }

        if (showSaved)
            LaunchPreview.Text = "已保存。  " + LaunchPreview.Text;
        return ProfileBox.SelectedItem as LaunchProfileRecord ?? profile;
    }

    private void OnNewProfile(object sender, RoutedEventArgs e)
    {
        if (Current is null)
            return;
        var profile = new LaunchProfileRecord
        {
            Id = Guid.NewGuid(),
            GameId = Current.Record.Id,
            Name = "新方案",
            Kind = LaunchKind.Executable,
            Arguments = "",
            ExecutablePath = Current.Record.ExecutablePath,
            WorkingDirectory = Current.Record.WorkingDirectory ?? Current.Record.InstallPath,
            IsDefault = Current.Record.Profiles.Count == 0,
        };
        App.Library.InsertProfile(profile);
        var fresh = App.Library.Get(Current.Record.Id);
        if (fresh is null)
            return;
        Current.Refresh(fresh);
        _suspend = true;
        ProfileBox.ItemsSource = null;
        ProfileBox.ItemsSource = Current.Record.Profiles;
        ProfileBox.SelectedItem = Current.Record.Profiles.FirstOrDefault(item => item.Id == profile.Id);
        _suspend = false;
        LoadProfileFields();
    }

    private async void OnDeleteProfile(object sender, RoutedEventArgs e)
    {
        if (Current is null || ProfileBox.SelectedItem is not LaunchProfileRecord profile)
            return;
        try
        {
            App.Library.DeleteProfile(Current.Record.Id, profile.Id);
        }
        catch (InvalidOperationException ex)
        {
            await Alert(ex.Message);
            return;
        }

        var fresh = App.Library.Get(Current.Record.Id);
        if (fresh is null)
            return;
        Current.Refresh(fresh);
        _suspend = true;
        ProfileBox.ItemsSource = null;
        ProfileBox.ItemsSource = Current.Record.Profiles;
        ProfileBox.SelectedItem = Current.Record.Profiles.FirstOrDefault(item => item.IsDefault);
        _suspend = false;
        LoadProfileFields();
    }

    private async void OnBrowseExe(object sender, RoutedEventArgs e)
    {
        var picker = new FileOpenPicker();
        InitializeWithWindow.Initialize(picker, WindowNative.GetWindowHandle(App.Window));
        picker.FileTypeFilter.Add(".exe");
        var file = await picker.PickSingleFileAsync();
        if (file is not null)
            ExeBox.Text = file.Path;
    }

    private async void OnBrowseWork(object sender, RoutedEventArgs e)
    {
        var picker = new FolderPicker();
        InitializeWithWindow.Initialize(picker, WindowNative.GetWindowHandle(App.Window));
        picker.FileTypeFilter.Add("*");
        var folder = await picker.PickSingleFolderAsync();
        if (folder is not null)
            WorkBox.Text = folder.Path;
    }

    private async void OnBrowsePreLaunch(object sender, RoutedEventArgs e)
    {
        var picked = await PickHookFileAsync();
        if (picked is not null)
            PreLaunchBox.Text = picked;
    }

    private async void OnBrowsePostExit(object sender, RoutedEventArgs e)
    {
        var picked = await PickHookFileAsync();
        if (picked is not null)
            PostExitBox.Text = picked;
    }

    private static async Task<string?> PickHookFileAsync()
    {
        var picker = new FileOpenPicker();
        InitializeWithWindow.Initialize(picker, WindowNative.GetWindowHandle(App.Window));
        picker.FileTypeFilter.Add(".exe");
        picker.FileTypeFilter.Add(".bat");
        picker.FileTypeFilter.Add(".cmd");
        picker.FileTypeFilter.Add(".ps1");
        var file = await picker.PickSingleFileAsync();
        return file?.Path;
    }

    private void GoScan(object sender, RoutedEventArgs e) => Frame.Navigate(typeof(ScanPage));

    private async Task Alert(string message)
    {
        var dialog = new ContentDialog
        {
            Title = "提示",
            Content = message,
            CloseButtonText = "好",
            XamlRoot = XamlRoot,
        };
        await dialog.ShowAsync();
    }
}
