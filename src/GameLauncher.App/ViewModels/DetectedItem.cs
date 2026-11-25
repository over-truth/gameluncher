using GameLauncher.Core.Models;
using GameLauncher.Core.Scanning;

namespace GameLauncher.ViewModels;

public sealed class DetectedItem : Observable
{
    private bool _checked;

    public DetectedItem(DetectedGame game, bool inLibrary)
    {
        Game = game;
        InLibrary = inLibrary;
        _checked = !inLibrary && game.Confidence == DetectionConfidence.High;
        var genre = game.Genre == Genre.Uncategorized ? GenreMapper.FromTitle(game.Title) : game.Genre;
        SelectedGenre = Labels.AllGenres.First(option => option.Genre == genre);
    }

    public DetectedGame Game { get; }
    public bool InLibrary { get; }
    public string Title => Game.Title;
    public string Detail
    {
        get
        {
            var confidence = Game.Confidence == DetectionConfidence.High ? "清单匹配" : "文件夹猜测";
            var library = InLibrary ? "已在库中" : "新发现";
            return $"{Labels.PlatformName(Game.Platform)}  ·  {confidence}  ·  {library}";
        }
    }
    public string InstallPath => Game.InstallPath;
    public IReadOnlyList<GenreOption> GenreOptions => Labels.AllGenres;
    public GenreOption SelectedGenre { get; set; }

    public bool IsChecked
    {
        get => _checked;
        set => Set(ref _checked, value);
    }
}
