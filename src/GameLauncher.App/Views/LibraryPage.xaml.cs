using System.Collections.ObjectModel;
using System.Diagnostics;
using GameLauncher;
using GameLauncher.Core.Launching;
using GameLauncher.Core.Models;
using GameLauncher.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.ApplicationModel.DataTransfer;
using Windows.Storage.Pickers;
using Windows.System;
using WinRT.Interop;

namespace GameLauncher.Views;

public sealed partial class LibraryPage : Page
{
    private readonly List<GameItemViewModel> _all = [];
    private readonly ObservableCollection<GameItemViewModel> _shown = [];
    private bool _hall = true;
    private bool _favoritesOnly;
    private bool _suspend;
    private CancellationTokenSource? _enrich;
    private (Guid Id, string? Problem)? _reveal;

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
        KindBox.ItemsSource = Labels.LaunchKinds;
        FavoriteFilterButton.Opacity = 0.55;
        Covers.ItemsSource = _shown;
        Filmstrip.ItemsSource = _shown;
        Loaded += (_, _) =>
        {
            App.Launcher.ActivityChanged += OnActivity;
            Reload();
            ApplyReveal();
        };
        Unloaded += (_, _) =>
        {
            App.Launcher.ActivityChanged -= OnActivity;
            _enrich?.Cancel();
        };
    }

    public bool HandleKey(VirtualKey key, bool ctrl)
    {
        if (ctrl && key == VirtualKey.F)
        {
            SearchBox.Focus(FocusState.Keyboard);
            SearchBox.SelectAll();
            return true;
        }

        if (key == VirtualKey.Escape)
        {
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

        if (!_hall || _shown.Count == 0 || key is not (VirtualKey.Left or VirtualKey.Right))
            return false;

        var index = Current is null ? 0 : _shown.IndexOf(Current);
        if (index < 0)
            index = 0;
        index = key == VirtualKey.Right ? Math.Min(_shown.Count - 1, index + 1) : Math.Max(0, index - 1);
        Filmstrip.SelectedItem = _shown[index];
        Filmstrip.ScrollIntoView(_shown[index]);
        return true;
    }

    private GameItemViewModel? Current => Filmstrip.SelectedItem as GameItemViewModel;

    private void Reload()
    {
        var selected = Current?.Record.Id;
        _all.Clear();
        foreach (var record in App.Library.ListGames())
        {
            if (record.IsHidden)
                continue;
            var vm = new GameItemViewModel(record) { State = App.Launcher.StateOf(record.Id) };
            vm.OpenCommand = new RelayCommand(() => Open(vm));
            vm.PlayCommand = new RelayCommand(() => _ = PlayOrLocate(vm));
            _all.Add(vm);
        }

        RefreshGenreFilters();
        ApplyFilter();
        if (selected is Guid id)
        {
            var match = _shown.FirstOrDefault(item => item.Record.Id == id);
            if (match is not null)
                Filmstrip.SelectedItem = match;
        }

        _enrich?.Cancel();
        _enrich = new CancellationTokenSource();
        var token = _enrich.Token;
        _ = App.Metadata.EnrichAsync(App.Library, _all.Select(item => item.Record).ToList(), record =>
        {
            DispatcherQueue.TryEnqueue(() => ApplyRecord(record));
        }, token);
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
        HeroTitle.Text = vm.Title;
        HeroMeta.Text = vm.HeroSubtitle;
        HeroSummary.Text = vm.Summary ?? "";
        HeroSummary.Visibility = vm.SummaryVisibility;
        PaintLaunch(vm);
        SetBackdrop(vm);
    }

    private void PaintLaunch(GameItemViewModel vm)
    {
        LaunchButton.Content = vm.LaunchLabel;
        LaunchButton.IsEnabled = vm.State != LaunchState.Running;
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
        if (text.Length > 0)
        {
            query = query.Where(item =>
                item.Title.Contains(text, StringComparison.OrdinalIgnoreCase) ||
                item.PlatformLabel.Contains(text, StringComparison.OrdinalIgnoreCase) ||
                item.GenreLabel.Contains(text, StringComparison.OrdinalIgnoreCase) ||
                (item.Record.Folder?.Contains(text, StringComparison.OrdinalIgnoreCase) ?? false));
        }

        if (_favoritesOnly)
            query = query.Where(item => item.Record.IsFavorite);

        if (FilterPlatformBox.SelectedItem is PlatformFilter { Platform: { } platform })
            query = query.Where(item => item.Record.Platform == platform);

        if (FilterGenreBox.SelectedItem is GenreFilter { Genre: { } genre })
            query = query.Where(item => item.Record.Genre == genre);

        var sort = SortBox.SelectedItem is SortOption option ? option.Sort : GameSort.Recent;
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

        var next = query.ToList();
        _suspend = true;
        _shown.Clear();
        foreach (var item in next)
            _shown.Add(item);
        _suspend = false;
        CountText.Text = _shown.Count == _all.Count
            ? $"{_all.Count} 个游戏"
            : $"{_shown.Count} / {_all.Count} 个游戏";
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
        var reorder = !_hall && CanReorder;
        Covers.CanReorderItems = reorder;
        Covers.CanDragItems = reorder;
        HintText.Text = reorder ? "拖动封面即可调整顺序。" : "";
        HintText.Visibility = reorder ? Visibility.Visible : Visibility.Collapsed;
        RebuildContinue();
        MarkViewButtons();

        if (!_hall || _shown.Count == 0)
            return;

        if (Current is null || !_shown.Contains(Current))
            Filmstrip.SelectedItem = _shown[0];
        else
            ShowHero(Current);
    }

    private void MarkViewButtons()
    {
        HallButton.Opacity = _hall ? 1 : 0.55;
        GridButton.Opacity = _hall ? 0.55 : 1;
    }

    private void SetBackdrop(GameItemViewModel vm)
    {
        var source = vm.Hero ?? (vm.CoverStretch == Stretch.UniformToFill ? vm.Cover : null);
        Backdrop.Source = source;
        Backdrop.Opacity = source is null ? 0 : 0.42;
    }

    private void ShowHero(GameItemViewModel vm)
    {
        foreach (var item in _all)
            item.IsSelected = ReferenceEquals(item, vm);
        _suspend = true;
        HeroTitle.Text = vm.Title;
        HeroMeta.Text = vm.HeroSubtitle;
        FavoriteButton.Content = vm.Record.IsFavorite ? "已收藏" : "收藏";
        PaintLaunch(vm);
        MoreLaunchButton.Visibility = vm.MoreLaunchVisibility;
        HeroSummary.Text = vm.Summary ?? "";
        HeroSummary.Visibility = vm.SummaryVisibility;
        SetBackdrop(vm);
        GameGenreBox.SelectedItem = Labels.AllGenres.First(option => option.Genre == vm.Record.Genre);
        ProfileBox.ItemsSource = null;
        ProfileBox.ItemsSource = vm.Record.Profiles;
        ProfileBox.SelectedItem = vm.Record.Profiles.FirstOrDefault(profile => profile.IsDefault) ?? vm.Record.Profiles.FirstOrDefault();
        _suspend = false;
        LoadProfileFields();
        Fade();
    }

    private void Fade()
    {
        HeroPanel.Opacity = 0.45;
        var animation = new Microsoft.UI.Xaml.Media.Animation.DoubleAnimation
        {
            From = 0.45,
            To = 1,
            Duration = new Duration(TimeSpan.FromMilliseconds(220)),
            EasingFunction = new Microsoft.UI.Xaml.Media.Animation.CubicEase { EasingMode = Microsoft.UI.Xaml.Media.Animation.EasingMode.EaseOut },
        };
        Microsoft.UI.Xaml.Media.Animation.Storyboard.SetTarget(animation, HeroPanel);
        Microsoft.UI.Xaml.Media.Animation.Storyboard.SetTargetProperty(animation, "Opacity");
        var board = new Microsoft.UI.Xaml.Media.Animation.Storyboard();
        board.Children.Add(animation);
        board.Begin();
    }

    private void OnFilmstripChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suspend)
            return;
        if (Current is GameItemViewModel vm)
            ShowHero(vm);
    }

    private void OnSearchChanged(object sender, TextChangedEventArgs e) => ApplyFilter();

    private void OnFilterChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suspend || SearchBox is null || FilterGenreBox.SelectedItem is null || FilterPlatformBox.SelectedItem is null)
            return;
        ApplyFilter();
    }

    private void OnFavoritesFilter(object sender, RoutedEventArgs e)
    {
        _favoritesOnly = !_favoritesOnly;
        FavoriteFilterButton.Opacity = _favoritesOnly ? 1 : 0.55;
        ApplyFilter();
    }

    private bool CanReorder =>
        !_favoritesOnly
        && string.IsNullOrWhiteSpace(SearchBox.Text)
        && FilterPlatformBox.SelectedItem is PlatformFilter { Platform: null }
        && FilterGenreBox.SelectedItem is GenreFilter { Genre: null };

    private bool IsFiltering => !CanReorder;

    private void RebuildContinue()
    {
        if (IsFiltering || _all.Count == 0)
        {
            ContinuePanel.Visibility = Visibility.Collapsed;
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

        ContinuePanel.Visibility = recent.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        ContinueList.ItemsSource = recent;
    }

    private void OnContinueClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is GameItemViewModel vm)
            Open(vm);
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

    public void ShowGameMenu(GameItemViewModel vm, FrameworkElement anchor)
    {
        var menu = new MenuFlyout();
        menu.Items.Add(Item(vm.LaunchLabel, "\uE768", () => _ = PrimaryAction(vm)));
        menu.Items.Add(Item("详情", "\uE70F", () => OpenDetail(vm)));
        menu.Items.Add(Item("重命名", "\uE8AC", () => _ = RenameGame(vm)));
        menu.Items.Add(FolderMenu(vm));
        menu.Items.Add(new MenuFlyoutSeparator());
        menu.Items.Add(Item("打开游戏目录", "\uE838", () => _ = OpenFolder(vm)));
        menu.Items.Add(Item("隐藏", "\uE7E8", () => _ = HideGame(vm)));
        menu.Items.Add(Item("移除", "\uE74D", () => _ = RemoveGame(vm)));
        menu.ShowAt(anchor);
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
        var move = new MenuFlyoutSubItem { Text = "移至文件夹" };
        foreach (var name in FolderNames())
        {
            var folder = name;
            var current = string.Equals(vm.Record.Folder, folder, StringComparison.OrdinalIgnoreCase);
            move.Items.Add(Item(current ? $"✓  {folder}" : folder, "\uE8B7", () => AssignFolder(vm, folder)));
        }

        if (move.Items.Count > 0)
            move.Items.Add(new MenuFlyoutSeparator());
        move.Items.Add(Item("新建文件夹…", "\uE710", () => _ = CreateFolder(vm)));
        if (!string.IsNullOrWhiteSpace(vm.Record.Folder))
            move.Items.Add(Item("移出文件夹", "\uE74D", () => AssignFolder(vm, null)));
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

    private void RefreshGame(GameItemViewModel vm)
    {
        var fresh = App.Library.Get(vm.Record.Id);
        if (fresh is null)
            return;
        vm.Refresh(fresh);
        ApplyFilter();
        if (ReferenceEquals(Current, vm))
            ShowHero(vm);
    }

    private static MenuFlyoutItem Item(string text, string glyph, Action action)
        => new()
        {
            Text = text,
            Icon = new FontIcon { Glyph = glyph },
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
        Filmstrip.SelectedItem = vm;
        Filmstrip.ScrollIntoView(vm);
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
            return;
        if (!_shown.Contains(vm))
        {
            _suspend = true;
            SearchBox.Text = "";
            FilterPlatformBox.SelectedIndex = 0;
            FilterGenreBox.SelectedIndex = 0;
            _suspend = false;
            _favoritesOnly = false;
            FavoriteFilterButton.Opacity = 0.55;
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
        Open(vm);
        DetailPane.Visibility = Visibility.Visible;
        LoadProfileFields();
    }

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
        FavoriteButton.Content = favorite ? "已收藏" : "收藏";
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

    private void GoScan(object sender, RoutedEventArgs e) => Frame.Navigate(typeof(ScanPage));

    private async Task Alert(string message)
    {
        var dialog = new ContentDialog
        {
            Title = "没能完成",
            Content = message,
            CloseButtonText = "好",
            XamlRoot = XamlRoot,
        };
        await dialog.ShowAsync();
    }
}
