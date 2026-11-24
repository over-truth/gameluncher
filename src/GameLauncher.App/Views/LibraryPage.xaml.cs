using System.Diagnostics;
using GameLauncher;
using GameLauncher.Core.Launching;
using GameLauncher.Core.Models;
using GameLauncher.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.Storage.Pickers;
using WinRT.Interop;

namespace GameLauncher.Views;

public sealed partial class LibraryPage : Page
{
    private readonly List<GameItemViewModel> _all = [];
    private List<GameItemViewModel> _shown = [];
    private bool _hall = true;
    private bool _suspend;
    private CancellationTokenSource? _enrich;

    public LibraryPage()
    {
        InitializeComponent();
        FilterGenreBox.ItemsSource = Labels.GenreFilters;
        FilterGenreBox.SelectedIndex = 0;
        FilterFolderBox.ItemsSource = new[] { new FolderChoice("all", "全部文件夹") };
        FilterFolderBox.SelectedIndex = 0;
        SortBox.ItemsSource = Labels.Sorts;
        SortBox.SelectedIndex = 0;
        GameGenreBox.ItemsSource = Labels.AllGenres;
        KindBox.ItemsSource = Labels.LaunchKinds;
        Loaded += (_, _) => Reload();
        Unloaded += (_, _) => _enrich?.Cancel();
    }

    private GameItemViewModel? Current => Filmstrip.SelectedItem as GameItemViewModel;

    private void Reload()
    {
        var selected = Current?.Record.Id;
        _all.Clear();
        foreach (var record in App.Library.ListGames())
        {
            var vm = new GameItemViewModel(record);
            vm.OpenCommand = new RelayCommand(() => Open(vm));
            vm.PlayCommand = new RelayCommand(() => _ = Play(vm));
            _all.Add(vm);
        }

        RebuildFolderFilter();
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
        SetBackdrop(vm);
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

        if (FilterFolderBox.SelectedItem is FolderChoice { Id: "none" })
            query = query.Where(item => string.IsNullOrWhiteSpace(item.Record.Folder));
        else if (FilterFolderBox.SelectedItem is FolderChoice { Id: { } folderId } && folderId.StartsWith("folder:", StringComparison.Ordinal))
        {
            var folder = folderId["folder:".Length..];
            query = query.Where(item => string.Equals(item.Record.Folder, folder, StringComparison.OrdinalIgnoreCase));
        }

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

        _shown = query.ToList();
        Covers.ItemsSource = _shown;
        Filmstrip.ItemsSource = _shown;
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
        if (Current is GameItemViewModel vm)
            ShowHero(vm);
    }

    private void OnSearchChanged(object sender, TextChangedEventArgs e) => ApplyFilter();

    private void OnFilterChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suspend || SearchBox is null || FilterGenreBox.SelectedItem is null || FilterFolderBox.SelectedItem is null)
            return;
        ApplyFilter();
    }

    private void RebuildFolderFilter()
    {
        var previous = (FilterFolderBox.SelectedItem as FolderChoice)?.Id;
        var choices = new List<FolderChoice>
        {
            new("all", "全部文件夹"),
            new("none", "未归类"),
        };
        foreach (var name in _all
                     .Select(item => item.Record.Folder)
                     .Where(name => !string.IsNullOrWhiteSpace(name))
                     .Distinct(StringComparer.CurrentCultureIgnoreCase)
                     .OrderBy(name => name, StringComparer.CurrentCultureIgnoreCase))
            choices.Add(new("folder:" + name, name!));

        _suspend = true;
        FilterFolderBox.ItemsSource = choices;
        FilterFolderBox.SelectedItem = choices.FirstOrDefault(choice => choice.Id == previous) ?? choices[0];
        _suspend = false;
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
        menu.Items.Add(Item("重命名", "\uE8AC", () => _ = RenameGame(vm)));
        menu.Items.Add(FolderMenu(vm));
        menu.Items.Add(new MenuFlyoutSeparator());
        menu.Items.Add(Item("打开游戏目录", "\uE838", () => _ = OpenFolder(vm)));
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
        RebuildFolderFilter();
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

    private sealed record FolderChoice(string Id, string Name);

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

    private async Task Play(GameItemViewModel vm)
    {
        var profile = vm.Record.Profiles.FirstOrDefault(item => item.IsDefault) ?? vm.Record.Profiles.FirstOrDefault();
        if (profile is null)
        {
            await Alert("这条游戏还没有启动方案。");
            return;
        }

        await Launch(vm, profile);
    }

    private async void OnLaunch(object sender, RoutedEventArgs e)
    {
        if (Current is null)
            return;
        var profile = SaveProfileFields(showSaved: false);
        if (profile is null)
            return;
        await Launch(Current, profile);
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

    private async void OnDelete(object sender, RoutedEventArgs e)
    {
        if (Current is null)
            return;
        var dialog = new ContentDialog
        {
            Title = "从游戏库移除",
            Content = $"移除「{Current.Title}」？磁盘上的游戏文件会留着。",
            PrimaryButtonText = "移除",
            CloseButtonText = "取消",
            XamlRoot = XamlRoot,
        };
        if (await dialog.ShowAsync() != ContentDialogResult.Primary)
            return;
        App.Library.DeleteGame(Current.Record.Id);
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
