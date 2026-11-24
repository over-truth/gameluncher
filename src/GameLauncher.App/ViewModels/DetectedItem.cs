using GameLauncher.Core.Models;
using GameLauncher.Core.Scanning;

namespace GameLauncher.ViewModels;

public sealed class DetectedItem : Observable
{
    private bool _checked;

    public DetectedItem(DetectedGame game)
    {
        Game = game;
        _checked = game.Confidence == DetectionConfidence.High;
        var genre = game.Genre == Genre.Uncategorized ? GenreMapper.FromTitle(game.Title) : game.Genre;
        SelectedGenre = Labels.AllGenres.First(option => option.Genre == genre);
    }

    public DetectedGame Game { get; }
    public string Title => Game.Title;
    public string Detail => $"{Labels.PlatformName(Game.Platform)}  ·  {(Game.Confidence == DetectionConfidence.High ? "清单匹配" : "请确认")}";
    public string InstallPath => Game.InstallPath;
    public IReadOnlyList<GenreOption> GenreOptions => Labels.AllGenres;
    public GenreOption SelectedGenre { get; set; }

    public bool IsChecked
    {
        get => _checked;
        set => Set(ref _checked, value);
    }
}
