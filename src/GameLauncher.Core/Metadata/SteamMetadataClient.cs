using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using GameLauncher.Core.Data;
using GameLauncher.Core.Models;
using GameLauncher.Core.Scanning;

namespace GameLauncher.Core.Metadata;

public sealed record SteamCandidate(string AppId, string Name, string? TinyImage);

public sealed class SteamMetadataClient
{
    private readonly HttpClient _http = new() { Timeout = TimeSpan.FromSeconds(15) };
    private readonly string _cacheDirectory;
    private readonly HashSet<string> _attempted = new(StringComparer.Ordinal);
    private readonly HashSet<string> _steamGridAttempted = new(StringComparer.Ordinal);
    private readonly HashSet<string> _igdbAttempted = new(StringComparer.Ordinal);
    private readonly HashSet<string> _keylessAttempted = new(StringComparer.Ordinal);
    private readonly HashSet<string> _iconAttempted = new(StringComparer.Ordinal);
    private readonly SemaphoreSlim _igdbTokenGate = new(1, 1);
    private string? _steamGridDbApiKey;
    private string? _igdbClientId;
    private string? _igdbClientSecret;
    private string? _igdbAccessToken;
    private DateTimeOffset _igdbTokenExpiresAt = DateTimeOffset.MinValue;

    public SteamMetadataClient(string cacheDirectory)
    {
        _cacheDirectory = cacheDirectory;
        Directory.CreateDirectory(cacheDirectory);
        _http.DefaultRequestHeaders.UserAgent.ParseAdd("GameLauncher/1.0");
    }

    public bool HasSteamGridDb => !string.IsNullOrWhiteSpace(_steamGridDbApiKey);

    public bool HasIgdb => !string.IsNullOrWhiteSpace(_igdbClientId) && !string.IsNullOrWhiteSpace(_igdbClientSecret);

    /// <summary>
    /// Sets optional third-party provider credentials (SteamGridDB API key,
    /// IGDB/Twitch client id + secret). Empty means that provider stays off;
    /// enrichment then behaves exactly as before.
    /// </summary>
    public void ConfigureExternal(string? steamGridDbApiKey, string? igdbClientId, string? igdbClientSecret)
    {
        _steamGridDbApiKey = string.IsNullOrWhiteSpace(steamGridDbApiKey) ? null : steamGridDbApiKey.Trim();
        _igdbClientId = string.IsNullOrWhiteSpace(igdbClientId) ? null : igdbClientId.Trim();
        _igdbClientSecret = string.IsNullOrWhiteSpace(igdbClientSecret) ? null : igdbClientSecret.Trim();
        _igdbAccessToken = null;
        _igdbTokenExpiresAt = DateTimeOffset.MinValue;
        _steamGridAttempted.Clear();
        _igdbAttempted.Clear();
        _keylessAttempted.Clear();
    }

    public async Task EnrichAsync(
        LibraryRepository library,
        IEnumerable<GameRecord> games,
        Action<GameRecord> updated,
        CancellationToken cancellationToken)
    {
        foreach (var game in games)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (game.MetadataLocked)
                continue;
            if (game.Platform != GamePlatform.Steam || string.IsNullOrWhiteSpace(game.PlatformAppId))
                continue;
            var needCover = NeedsCover(game);
            var needHero = NeedsHero(game);
            var needLogo = string.IsNullOrWhiteSpace(game.LogoPath);
            var needGenre = game.Genre == Genre.Uncategorized;
            var needSummary = string.IsNullOrWhiteSpace(game.Summary);
            var needSteamFacts = string.IsNullOrWhiteSpace(game.Developer) || game.ReleaseYear is null;
            if (!needCover && !needHero && !needLogo && !needGenre && !needSummary && !needSteamFacts)
                continue;
            if (!_attempted.Add(game.PlatformAppId))
                continue;

            var genre = game.Genre;
            string? summary = null;
            string? developer = null;
            int? releaseYear = null;
            if (needGenre || needSummary || needSteamFacts)
            {
                try
                {
                    var details = await FetchDetailsAsync(game.PlatformAppId, cancellationToken).ConfigureAwait(false);
                    if (needGenre && details.Genre != Genre.Uncategorized)
                        genre = details.Genre;
                    if (needSummary)
                        summary = details.Summary;
                    developer = details.Developer;
                    releaseYear = details.ReleaseYear;
                }
                catch (Exception ex) when (ex is HttpRequestException or IOException or JsonException || ex is TaskCanceledException && !cancellationToken.IsCancellationRequested)
                {
                }
            }

            string? cover = null;
            string? hero = null;
            string? logo = null;
            if (needCover)
                cover = await DownloadFirstAsync(CoverUrls(game.PlatformAppId), $"{game.PlatformAppId}-cover", cancellationToken).ConfigureAwait(false);
            if (needHero)
                hero = await DownloadFirstAsync(HeroUrls(game.PlatformAppId), $"{game.PlatformAppId}-hero", cancellationToken).ConfigureAwait(false);
            if (needLogo)
                logo = await DownloadFirstAsync(LogoUrls(game.PlatformAppId), $"{game.PlatformAppId}-logo", cancellationToken).ConfigureAwait(false);

            if (cover is null && hero is null && logo is null && genre == game.Genre && summary is null
                && developer is null && releaseYear is null)
                continue;

            library.UpdateArtwork(
                game.Id,
                genre,
                cover,
                hero,
                replaceCover: cover is not null,
                replaceHero: hero is not null,
                summary: summary,
                logoPath: logo,
                replaceLogo: logo is not null);
            if (developer is not null || releaseYear is not null)
                library.UpdateExternalMetadata(game.Id, developer: developer, releaseYear: releaseYear);
            var fresh = library.Get(game.Id);
            if (fresh is not null)
                updated(fresh);

            await Task.Delay(250, cancellationToken).ConfigureAwait(false);
        }

        await FillByNameAsync(library, games, updated, cancellationToken).ConfigureAwait(false);

        // Optional third-party sources fill whatever Steam could not: community
        // artwork for non-Steam games (SteamGridDB) and structured facts like
        // developer / release year / summary (IGDB). Both are no-ops until the
        // user pastes keys in Settings.
        await EnrichSteamGridDbAsync(library, games, updated, cancellationToken).ConfigureAwait(false);
        if (HasIgdb)
            await EnrichIgdbAsync(library, games, updated, cancellationToken).ConfigureAwait(false);
        else
            await EnrichKeylessFactsAsync(library, games, updated, cancellationToken).ConfigureAwait(false);
        await ApplyIconCoverFallbackAsync(library, games, updated, cancellationToken).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<SteamCandidate>> SearchCandidatesAsync(string query, CancellationToken cancellationToken)
    {
        var results = new List<SteamCandidate>();
        if (string.IsNullOrWhiteSpace(query))
            return results;

        try
        {
            foreach (var (id, name, icon) in await SearchCommunityAsync(query, cancellationToken).ConfigureAwait(false))
            {
                results.Add(new SteamCandidate(id, name, icon));
                if (results.Count >= 10)
                    break;
            }
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or JsonException || ex is TaskCanceledException && !cancellationToken.IsCancellationRequested)
        {
        }

        return results;
    }

    public async Task<GameRecord?> ApplyMatchAsync(
        LibraryRepository library,
        GameRecord game,
        string appId,
        CancellationToken cancellationToken)
    {
        var genre = game.Genre;
        string? summary = null;
        string? developer = null;
        int? releaseYear = null;
        try
        {
            var details = await FetchDetailsAsync(appId, cancellationToken).ConfigureAwait(false);
            if (details.Genre != Genre.Uncategorized)
                genre = details.Genre;
            summary = details.Summary;
            developer = details.Developer;
            releaseYear = details.ReleaseYear;
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or JsonException || ex is TaskCanceledException && !cancellationToken.IsCancellationRequested)
        {
        }

        var cover = await DownloadFirstAsync(CoverUrls(appId), $"{appId}-cover", cancellationToken).ConfigureAwait(false);
        var hero = await DownloadFirstAsync(HeroUrls(appId), $"{appId}-hero", cancellationToken).ConfigureAwait(false);
        var logo = await DownloadFirstAsync(LogoUrls(appId), $"{appId}-logo", cancellationToken).ConfigureAwait(false);

        library.UpdateArtwork(
            game.Id,
            genre,
            cover,
            hero,
            replaceCover: cover is not null,
            replaceHero: hero is not null,
            summary: summary,
            logoPath: logo,
            replaceLogo: logo is not null,
            force: true);
        if (developer is not null || releaseYear is not null)
            library.UpdateExternalMetadata(game.Id, developer: developer, releaseYear: releaseYear, force: true);
        return library.Get(game.Id);
    }

    private static bool NeedsCover(GameRecord game)
        => string.IsNullOrWhiteSpace(game.CoverPath)
            || ImageSize.IsWide(game.CoverPath)
            || IconCoverGenerator.IsGeneratedIconCover(game.CoverPath);

    private static bool NeedsHero(GameRecord game)
        => string.IsNullOrWhiteSpace(game.HeroPath)
            || IconCoverGenerator.IsGeneratedIconHero(game.HeroPath)
            || string.Equals(game.HeroPath, game.CoverPath, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Final fallback for titles no online source could cover confidently:
    /// render the game's own exe/ico icon at cover proportions. Generated
    /// files are named *-icon-cover/-icon-hero so later online passes treat
    /// them as placeholders and may replace them with real artwork.
    /// </summary>
    private async Task ApplyIconCoverFallbackAsync(
        LibraryRepository library,
        IEnumerable<GameRecord> games,
        Action<GameRecord>? updated,
        CancellationToken cancellationToken)
    {
        foreach (var snapshot in games.ToList())
        {
            cancellationToken.ThrowIfCancellationRequested();
            var game = library.Get(snapshot.Id) ?? snapshot;
            if (game.MetadataLocked)
                continue;
            // Missing art, or a v1 generated file (no "2" marker) that should
            // be regenerated once with the current composition.
            var wantCover = string.IsNullOrWhiteSpace(game.CoverPath)
                || (IconCoverGenerator.IsGeneratedIconCover(game.CoverPath)
                    && !game.CoverPath!.Contains("-icon-cover2", StringComparison.OrdinalIgnoreCase));
            var wantHero = string.IsNullOrWhiteSpace(game.HeroPath)
                || (IconCoverGenerator.IsGeneratedIconHero(game.HeroPath)
                    && !game.HeroPath!.Contains("-icon-hero2", StringComparison.OrdinalIgnoreCase))
                || string.Equals(game.HeroPath, game.CoverPath, StringComparison.OrdinalIgnoreCase);
            if (!wantCover && !wantHero)
                continue;
            if (!_iconAttempted.Add(game.Id.ToString("N")))
                continue;
            try
            {
                if (!IconCoverGenerator.TryGenerateForGame(_cacheDirectory, game, wantCover, wantHero, out var cover, out var hero))
                    continue;
                library.UpdateArtwork(
                    game.Id,
                    game.Genre,
                    cover,
                    hero,
                    replaceCover: cover is not null,
                    replaceHero: hero is not null);
                var fresh = library.Get(game.Id);
                if (fresh is not null)
                    updated?.Invoke(fresh);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException
                || ex is TaskCanceledException && !cancellationToken.IsCancellationRequested)
            {
            }

            await Task.Delay(60, cancellationToken).ConfigureAwait(false);
        }
    }

    // ---- SteamGridDB + IGDB (optional, key-gated) ----

    /// <summary>Runs both optional providers over a snapshot (used by the Settings "补全全库" action).</summary>
    public async Task EnrichExternalAsync(
        LibraryRepository library,
        IEnumerable<GameRecord> games,
        Action<GameRecord> updated,
        CancellationToken cancellationToken)
    {
        _steamGridAttempted.Clear();
        _igdbAttempted.Clear();
        _keylessAttempted.Clear();
        var snapshot = games.ToList();
        await EnrichSteamGridDbAsync(library, snapshot, updated, cancellationToken).ConfigureAwait(false);
        if (HasIgdb)
            await EnrichIgdbAsync(library, snapshot, updated, cancellationToken).ConfigureAwait(false);
        else
            await EnrichKeylessFactsAsync(library, snapshot, updated, cancellationToken).ConfigureAwait(false);
        await ApplyIconCoverFallbackAsync(library, snapshot, updated, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Manual one-game refresh for the detail pane button. SteamGridDB art
    /// replaces current art; IGDB facts fill missing fields and store ids
    /// (a good Steam summary is never overwritten by IGDB prose). Bypasses
    /// the metadata lock, like the existing Steam rematch.
    /// </summary>
    public async Task<GameRecord?> ApplyExternalMatchAsync(
        LibraryRepository library,
        GameRecord game,
        CancellationToken cancellationToken)
    {
        try
        {
            // Keyed v2 when a key exists, keyless public endpoints otherwise.
            await EnrichSteamGridDbGameAsync(library, game, null, cancellationToken, forceArt: true).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or JsonException || ex is TaskCanceledException && !cancellationToken.IsCancellationRequested)
        {
        }

        try
        {
            if (HasIgdb)
                await EnrichIgdbGameAsync(library, game, null, cancellationToken, forceArt: false, forceInfo: true).ConfigureAwait(false);
            else
                await EnrichKeylessFactsGameAsync(library, game, null, cancellationToken, forceArt: false, forceInfo: true).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or JsonException || ex is TaskCanceledException && !cancellationToken.IsCancellationRequested)
        {
        }

        try
        {
            await ApplyIconCoverFallbackAsync(library, [game], null, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException
            || ex is TaskCanceledException && !cancellationToken.IsCancellationRequested)
        {
        }

        return library.Get(game.Id);
    }

    private async Task EnrichSteamGridDbAsync(
        LibraryRepository library,
        IEnumerable<GameRecord> games,
        Action<GameRecord> updated,
        CancellationToken cancellationToken)
    {
        // Works with or without a key: keyed path uses the official v2 API,
        // keyless path uses SteamGridDB's public website endpoints.
        foreach (var snapshot in games.ToList())
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!_steamGridAttempted.Add(snapshot.Id.ToString("N")))
                continue;
            try
            {
                if (await EnrichSteamGridDbGameAsync(library, snapshot, updated, cancellationToken, forceArt: false).ConfigureAwait(false))
                    await Task.Delay(300, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is HttpRequestException or IOException or JsonException
                || ex is TaskCanceledException && !cancellationToken.IsCancellationRequested)
            {
            }
        }
    }

    private async Task EnrichIgdbAsync(
        LibraryRepository library,
        IEnumerable<GameRecord> games,
        Action<GameRecord> updated,
        CancellationToken cancellationToken)
    {
        if (!HasIgdb)
            return;
        foreach (var snapshot in games.ToList())
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!_igdbAttempted.Add(snapshot.Id.ToString("N")))
                continue;
            try
            {
                if (await EnrichIgdbGameAsync(library, snapshot, updated, cancellationToken, forceArt: false, forceInfo: false).ConfigureAwait(false))
                    await Task.Delay(260, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is HttpRequestException or IOException or JsonException
                || ex is TaskCanceledException && !cancellationToken.IsCancellationRequested)
            {
            }
        }
    }

    private async Task<bool> EnrichSteamGridDbGameAsync(
        LibraryRepository library,
        GameRecord snapshot,
        Action<GameRecord>? updated,
        CancellationToken cancellationToken,
        bool forceArt)
    {
        var game = library.Get(snapshot.Id) ?? snapshot;
        if (!forceArt && game.MetadataLocked)
            return false;
        var needCover = NeedsCover(game);
        var needHero = NeedsHero(game);
        var needLogo = string.IsNullOrWhiteSpace(game.LogoPath);
        if (!forceArt && !needCover && !needHero && !needLogo)
            return false;

        var gridId = await ResolveSteamGridIdAsync(game, cancellationToken).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(gridId))
            return false;

        var changed = false;
        if (!string.Equals(game.SteamGridId, gridId, StringComparison.Ordinal))
        {
            library.UpdateExternalMetadata(game.Id, steamGridId: gridId, force: forceArt);
            changed = true;
        }

        var stem = game.Id.ToString("N");
        string? cover = null;
        string? hero = null;
        string? logo = null;
        if (needCover || forceArt)
        {
            var image = await FetchSteamGridImageForSlotAsync("grid", gridId, cancellationToken).ConfigureAwait(false);
            if (image is not null)
                cover = await DownloadFirstAsync([image.Url], stem + "-sgdb-cover", cancellationToken).ConfigureAwait(false);
        }

        if (needHero || forceArt)
        {
            var image = await FetchSteamGridImageForSlotAsync("hero", gridId, cancellationToken).ConfigureAwait(false);
            if (image is not null)
                hero = await DownloadFirstAsync([image.Url], stem + "-sgdb-hero", cancellationToken).ConfigureAwait(false);
        }

        if (needLogo || forceArt)
        {
            var image = await FetchSteamGridImageForSlotAsync("logo", gridId, cancellationToken).ConfigureAwait(false);
            if (image is not null)
                logo = await DownloadFirstAsync([image.Url], stem + "-sgdb-logo", cancellationToken).ConfigureAwait(false);
        }

        if (cover is null && hero is null && logo is null)
            return changed;
        library.UpdateArtwork(
            game.Id,
            game.Genre,
            cover,
            hero,
            replaceCover: cover is not null && (forceArt || IconCoverGenerator.IsGeneratedIconCover(game.CoverPath)),
            replaceHero: hero is not null && (forceArt || IconCoverGenerator.IsGeneratedIconHero(game.HeroPath)),
            logoPath: logo,
            replaceLogo: forceArt && logo is not null,
            force: forceArt);
        var fresh = library.Get(game.Id);
        if (fresh is not null)
            updated?.Invoke(fresh);
        return true;
    }

    private async Task<bool> EnrichIgdbGameAsync(
        LibraryRepository library,
        GameRecord snapshot,
        Action<GameRecord>? updated,
        CancellationToken cancellationToken,
        bool forceArt,
        bool forceInfo)
    {
        var game = library.Get(snapshot.Id) ?? snapshot;
        if (!forceArt && !forceInfo && game.MetadataLocked)
            return false;
        var needCover = NeedsCover(game);
        var needHero = NeedsHero(game);
        var needSummary = string.IsNullOrWhiteSpace(game.Summary);
        var needGenre = game.Genre == Genre.Uncategorized;
        var needFacts = string.IsNullOrWhiteSpace(game.Developer) || game.ReleaseYear is null;
        if (!forceInfo && !needCover && !needHero && !needSummary && !needGenre && !needFacts)
            return false;

        var match = await FetchIgdbMatchAsync(game, cancellationToken).ConfigureAwait(false);
        if (match is null)
            return false;

        var changed = false;
        if (!string.Equals(game.IgdbId, match.Id, StringComparison.Ordinal)
            || !string.Equals(game.Developer, match.Developer, StringComparison.Ordinal)
            || game.ReleaseYear != match.ReleaseYear)
        {
            library.UpdateExternalMetadata(
                game.Id,
                developer: match.Developer,
                releaseYear: match.ReleaseYear,
                igdbId: match.Id,
                force: forceInfo);
            changed = true;
        }

        var genre = needGenre ? ExternalGenreHint.FromIgdbLabels(match.GenreLabels) : game.Genre;
        var summary = needSummary ? CleanSummary(match.Summary) : null;
        var stem = game.Id.ToString("N");
        string? cover = null;
        string? hero = null;
        if ((needCover || forceArt) && !string.IsNullOrWhiteSpace(match.CoverImageId))
            cover = await DownloadFirstAsync([IgdbParser.CoverUrl(match.CoverImageId)], stem + "-igdb-cover", cancellationToken).ConfigureAwait(false);
        if ((needHero || forceArt) && match.ArtworkImageIds.Count > 0)
            hero = await DownloadFirstAsync([IgdbParser.ArtworkUrl(match.ArtworkImageIds[0])], stem + "-igdb-hero", cancellationToken).ConfigureAwait(false);

        if (cover is null && hero is null && genre == game.Genre && summary is null)
            return changed;
        library.UpdateArtwork(
            game.Id,
            genre,
            cover,
            hero,
            replaceCover: cover is not null && (forceArt || IconCoverGenerator.IsGeneratedIconCover(game.CoverPath)),
            replaceHero: hero is not null && (forceArt || IconCoverGenerator.IsGeneratedIconHero(game.HeroPath)),
            summary: summary,
            force: forceInfo);
        var fresh = library.Get(game.Id);
        if (fresh is not null)
            updated?.Invoke(fresh);
        return true;
    }

    // ---- Keyless Wikidata / Wikipedia facts (no credentials needed) ----

    private sealed record KeylessFacts(
        string? Developer,
        int? ReleaseYear,
        IReadOnlyList<string> GenreLabels,
        string? Summary,
        string? ImageUrl);

    private async Task EnrichKeylessFactsAsync(
        LibraryRepository library,
        IEnumerable<GameRecord> games,
        Action<GameRecord> updated,
        CancellationToken cancellationToken)
    {
        foreach (var snapshot in games.ToList())
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!_keylessAttempted.Add(snapshot.Id.ToString("N")))
                continue;
            try
            {
                if (await EnrichKeylessFactsGameAsync(library, snapshot, updated, cancellationToken, forceArt: false, forceInfo: false).ConfigureAwait(false))
                    await Task.Delay(300, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is HttpRequestException or IOException or JsonException
                || ex is TaskCanceledException && !cancellationToken.IsCancellationRequested)
            {
            }
        }
    }

    private async Task<bool> EnrichKeylessFactsGameAsync(
        LibraryRepository library,
        GameRecord snapshot,
        Action<GameRecord>? updated,
        CancellationToken cancellationToken,
        bool forceArt,
        bool forceInfo)
    {
        var game = library.Get(snapshot.Id) ?? snapshot;
        if (!forceArt && !forceInfo && game.MetadataLocked)
            return false;
        var needCover = NeedsCover(game);
        var needSummary = string.IsNullOrWhiteSpace(game.Summary);
        var needGenre = game.Genre == Genre.Uncategorized;
        var needFacts = string.IsNullOrWhiteSpace(game.Developer) || game.ReleaseYear is null;
        if (!forceInfo && !needCover && !needSummary && !needGenre && !needFacts)
            return false;

        var facts = await FetchKeylessFactsAsync(game, cancellationToken).ConfigureAwait(false);
        if (facts is null)
            return false;

        var changed = false;
        if (!string.Equals(game.Developer, facts.Developer, StringComparison.Ordinal) && !string.IsNullOrWhiteSpace(facts.Developer)
            || game.ReleaseYear != facts.ReleaseYear && facts.ReleaseYear is not null)
        {
            library.UpdateExternalMetadata(
                game.Id,
                developer: facts.Developer,
                releaseYear: facts.ReleaseYear,
                force: forceInfo);
            changed = true;
        }

        var genre = needGenre ? ExternalGenreHint.FromIgdbLabels(facts.GenreLabels) : game.Genre;
        var summary = needSummary ? CleanSummary(facts.Summary) : null;
        string? cover = null;
        if ((needCover || forceArt) && !string.IsNullOrWhiteSpace(facts.ImageUrl))
            cover = await DownloadFirstAsync([facts.ImageUrl], game.Id.ToString("N") + "-wiki-cover", cancellationToken).ConfigureAwait(false);
        if (cover is null && genre == game.Genre && summary is null)
            return changed;
        library.UpdateArtwork(
            game.Id,
            genre,
            cover,
            null,
            replaceCover: cover is not null && (forceArt || IconCoverGenerator.IsGeneratedIconCover(game.CoverPath)),
            replaceHero: false,
            summary: summary,
            force: forceInfo);
        var fresh = library.Get(game.Id);
        if (fresh is not null)
            updated?.Invoke(fresh);
        return true;
    }

    private async Task<KeylessFacts?> FetchKeylessFactsAsync(GameRecord game, CancellationToken cancellationToken)
    {
        try
        {
            string? developer = null;
            int? releaseYear = null;
            var genreLabels = new List<string>();
            string? summary = null;
            string? image = null;

            var qid = await ResolveWikidataIdAsync(game.Title, cancellationToken).ConfigureAwait(false);
            if (qid is not null)
            {
                var entityJson = await GetWikidataEntityJsonAsync(qid, cancellationToken).ConfigureAwait(false);
                var info = entityJson is null ? null : WikidataParser.ParseEntity(entityJson, qid);
                if (info is not null)
                {
                    releaseYear = info.ReleaseYear;
                    if (info.DeveloperIds.Count > 0)
                    {
                        var labels = await ResolveWikidataLabelsAsync(info.DeveloperIds, cancellationToken).ConfigureAwait(false);
                        if (labels.TryGetValue(info.DeveloperIds[0], out var developerLabel))
                            developer = developerLabel.Zh ?? developerLabel.En;
                    }

                    if (info.GenreIds.Count > 0)
                    {
                        var labels = await ResolveWikidataLabelsAsync(info.GenreIds, cancellationToken).ConfigureAwait(false);
                        foreach (var genreId in info.GenreIds)
                        {
                            if (!labels.TryGetValue(genreId, out var genreLabel))
                                continue;
                            if (!string.IsNullOrWhiteSpace(genreLabel.En))
                                genreLabels.Add(genreLabel.En!);
                            if (!string.IsNullOrWhiteSpace(genreLabel.Zh))
                                genreLabels.Add(genreLabel.Zh!);
                        }
                    }

                    WikiSummaryInfo? wiki = null;
                    if (!string.IsNullOrWhiteSpace(info.ZhWikiTitle))
                        wiki = await FetchWikipediaSummaryAsync("zh", info.ZhWikiTitle, cancellationToken).ConfigureAwait(false);
                    if (wiki is null && !string.IsNullOrWhiteSpace(info.EnWikiTitle))
                        wiki = await FetchWikipediaSummaryAsync("en", info.EnWikiTitle, cancellationToken).ConfigureAwait(false);
                    summary = wiki?.Extract;
                    image = wiki?.ImageUrl;
                }
            }

            if (string.IsNullOrWhiteSpace(summary) && string.IsNullOrWhiteSpace(image))
            {
                foreach (var (language, guess) in WikipediaTitleGuesses(game.Title))
                {
                    var wiki = await FetchWikipediaSummaryAsync(language, guess, cancellationToken).ConfigureAwait(false);
                    if (wiki is null)
                        continue;
                    summary = wiki.Extract;
                    image = wiki.ImageUrl;
                    break;
                }
            }

            var hasAnything = developer is not null || releaseYear is not null || genreLabels.Count > 0
                || summary is not null || image is not null;
            return hasAnything
                ? new KeylessFacts(developer, releaseYear, genreLabels, summary, image)
                : null;
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or JsonException
            || ex is TaskCanceledException && !cancellationToken.IsCancellationRequested)
        {
            return null;
        }
    }

    private static IEnumerable<(string Language, string Title)> WikipediaTitleGuesses(string title)
    {
        var trimmed = title.Trim();
        var underscored = trimmed.Replace(' ', '_');
        var isCjk = trimmed.Any(character => character is >= '\u4e00' and <= '\u9fff');
        if (isCjk)
        {
            yield return ("zh", trimmed);
            yield return ("en", underscored);
            yield return ("en", underscored + "_(video_game)");
        }
        else
        {
            yield return ("en", underscored);
            yield return ("en", underscored + "_(video_game)");
            yield return ("zh", trimmed);
        }
    }

    private async Task<string?> ResolveWikidataIdAsync(string title, CancellationToken cancellationToken)
    {
        var english = await SearchWikidataAsync(title, "en", cancellationToken).ConfigureAwait(false);
        var chinese = await SearchWikidataAsync(title, "zh", cancellationToken).ConfigureAwait(false);
        return WikidataParser.BestMatch(title, english, chinese)?.Id;
    }

    private async Task<IReadOnlyList<WikidataCandidate>> SearchWikidataAsync(string title, string language, CancellationToken cancellationToken)
    {
        var json = await GetKeylessJsonAsync(
            "https://www.wikidata.org/w/api.php?action=wbsearchentities"
            + $"&search={Uri.EscapeDataString(title)}&language={language}&type=item&format=json&limit=5",
            cancellationToken).ConfigureAwait(false);
        return json is null ? [] : WikidataParser.ParseSearch(json);
    }

    private async Task<string?> GetWikidataEntityJsonAsync(string qid, CancellationToken cancellationToken)
        => await GetKeylessJsonAsync(
            "https://www.wikidata.org/w/api.php?action=wbgetentities"
            + $"&ids={Uri.EscapeDataString(qid)}&props={Uri.EscapeDataString("claims|sitelinks|labels")}"
            + $"&languages={Uri.EscapeDataString("zh|en")}&format=json",
            cancellationToken).ConfigureAwait(false);

    private async Task<IReadOnlyDictionary<string, (string? Zh, string? En)>> ResolveWikidataLabelsAsync(
        IReadOnlyList<string> ids,
        CancellationToken cancellationToken)
    {
        var json = await GetKeylessJsonAsync(
            "https://www.wikidata.org/w/api.php?action=wbgetentities"
            + $"&ids={Uri.EscapeDataString(string.Join("|", ids))}&props=labels"
            + $"&languages={Uri.EscapeDataString("zh|en")}&format=json",
            cancellationToken).ConfigureAwait(false);
        return json is null ? new Dictionary<string, (string?, string?)>() : WikidataParser.ParseLabels(json);
    }

    private async Task<WikiSummaryInfo?> FetchWikipediaSummaryAsync(string language, string title, CancellationToken cancellationToken)
    {
        var host = language == "zh" ? "zh.wikipedia.org" : "en.wikipedia.org";
        var json = await GetKeylessJsonAsync(
            $"https://{host}/api/rest_v1/page/summary/{Uri.EscapeDataString(title)}",
            cancellationToken).ConfigureAwait(false);
        if (json is null)
            return null;
        try
        {
            return WikipediaSummaryParser.Parse(json);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private async Task<string?> GetKeylessJsonAsync(string url, CancellationToken cancellationToken)
    {
        try
        {
            return await _http.GetStringAsync(url, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException
            || ex is TaskCanceledException && !cancellationToken.IsCancellationRequested)
        {
            return null;
        }
    }

    private async Task<string?> ResolveSteamGridIdAsync(GameRecord game, CancellationToken cancellationToken)
    {
        if (!string.IsNullOrWhiteSpace(game.SteamGridId))
            return game.SteamGridId;

        if (!HasSteamGridDb)
        {
            // Keyless path: the website's own public autocomplete endpoint.
            var publicJson = await GetSteamGridPublicAutocompleteAsync(game.Title, cancellationToken).ConfigureAwait(false);
            return publicJson is null
                ? null
                : BestSteamGridGame(game.Title, SteamGridDbParser.ParseGames(publicJson))?.Id;
        }

        if (game.Platform == GamePlatform.Steam && !string.IsNullOrWhiteSpace(game.PlatformAppId))
        {
            var bySteam = await GetSteamGridDbAsync($"games/steam/{Uri.EscapeDataString(game.PlatformAppId)}", cancellationToken).ConfigureAwait(false);
            if (bySteam is not null)
            {
                var mapped = SteamGridDbParser.ParseGames(bySteam);
                if (mapped.Count > 0)
                    return mapped[0].Id;
            }
        }

        var search = await GetSteamGridDbAsync($"search/autocomplete/{Uri.EscapeDataString(game.Title)}", cancellationToken).ConfigureAwait(false);
        if (search is null)
            return null;
        return BestSteamGridGame(game.Title, SteamGridDbParser.ParseGames(search))?.Id;
    }

    private static SteamGridGame? BestSteamGridGame(string title, IReadOnlyList<SteamGridGame> candidates)
    {
        SteamGridGame? best = null;
        var bestScore = 0;
        foreach (var candidate in candidates)
        {
            var score = SteamCoverLookup.Score(title, candidate.Name);
            if (score > bestScore)
            {
                best = candidate;
                bestScore = score;
            }
        }

        return bestScore >= 92 ? best : null;
    }

    private async Task<SteamGridImage?> FetchSteamGridImageForSlotAsync(string slot, string gridId, CancellationToken cancellationToken)
    {
        if (HasSteamGridDb)
        {
            var path = slot switch
            {
                "grid" => $"grids/game/{gridId}?dimensions=600x900",
                "hero" => $"grids/game/{gridId}?dimensions=920x430",
                _ => $"logos/game/{gridId}",
            };
            var json = await GetSteamGridDbAsync(path, cancellationToken).ConfigureAwait(false);
            return json is null ? null : SteamGridDbParser.BestImage(SteamGridDbParser.ParseImages(json));
        }

        var dimensions = slot == "grid" ? new[] { "600x900" } : new[] { "all" };
        var publicJson = await PostSteamGridPublicAssetsAsync(slot, dimensions, gridId, cancellationToken).ConfigureAwait(false);
        return publicJson is null ? null : SteamGridDbParser.BestImage(SteamGridDbParser.ParsePublicAssets(publicJson));
    }

    private async Task<string?> GetSteamGridPublicAutocompleteAsync(string title, CancellationToken cancellationToken)
    {
        try
        {
            var term = Uri.EscapeDataString(title.Trim().ToLowerInvariant());
            return await _http.GetStringAsync(
                $"https://www.steamgriddb.com/api/public/search/autocomplete?term={term}",
                cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException
            || ex is TaskCanceledException && !cancellationToken.IsCancellationRequested)
        {
            return null;
        }
    }

    private async Task<string?> PostSteamGridPublicAssetsAsync(
        string assetType,
        IReadOnlyList<string> dimensions,
        string gridId,
        CancellationToken cancellationToken)
    {
        if (!long.TryParse(gridId, out var numericId))
            return null;
        var dimensionArray = new JsonArray();
        foreach (var dimension in dimensions)
            dimensionArray.Add(JsonValue.Create(dimension));
        var payload = new JsonObject
        {
            ["styles"] = new JsonArray(JsonValue.Create("all")),
            ["languages"] = new JsonArray(JsonValue.Create("all")),
            ["dimensions"] = dimensionArray,
            ["formats"] = new JsonArray(JsonValue.Create("all")),
            ["order"] = "score_desc",
            ["game_id"] = new JsonArray(JsonValue.Create(numericId)),
            ["static"] = true,
            ["animated"] = false,
            ["nsfw"] = false,
            ["epilepsy"] = false,
            ["humor"] = true,
            ["untagged"] = true,
            ["asset_type"] = assetType,
            ["page"] = 1,
            ["limit"] = 12,
            ["user_steam64"] = null,
            ["user_steam64_likes"] = null,
        };
        try
        {
            using var content = new StringContent(payload.ToJsonString(), Encoding.UTF8, "application/json");
            var json = await _http.PostAsync(
                "https://www.steamgriddb.com/api/public/search/assets",
                content,
                cancellationToken).ConfigureAwait(false);
            if (!json.IsSuccessStatusCode)
                return null;
            return await json.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException
            || ex is TaskCanceledException && !cancellationToken.IsCancellationRequested)
        {
            return null;
        }
    }

    private async Task<string?> GetSteamGridDbAsync(string path, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(_steamGridDbApiKey))
            return null;
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, "https://www.steamgriddb.com/api/v2/" + path);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _steamGridDbApiKey);
            using var response = await _http.SendAsync(request, cancellationToken).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
                return null;
            return await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException
            || ex is TaskCanceledException && !cancellationToken.IsCancellationRequested)
        {
            return null;
        }
    }

    private const string IgdbFields =
        "name,summary,genres.name,first_release_date,cover.image_id,artworks.image_id," +
        "involved_companies.company.name,involved_companies.developer";

    private async Task<IgdbGame?> FetchIgdbMatchAsync(GameRecord game, CancellationToken cancellationToken)
    {
        var token = await GetIgdbAccessTokenAsync(cancellationToken).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(token))
            return null;

        string body;
        if (!string.IsNullOrWhiteSpace(game.IgdbId) && long.TryParse(game.IgdbId, out var cachedId))
        {
            body = $"fields {IgdbFields}; where id = {cachedId};";
            var cachedJson = await PostIgdbAsync(body, token, cancellationToken).ConfigureAwait(false);
            IReadOnlyList<IgdbGame> cached = cachedJson is null ? [] : IgdbParser.ParseGames(cachedJson);
            return cached.Count > 0 ? cached[0] : null;
        }

        var escaped = game.Title.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("\"", "\\\"", StringComparison.Ordinal);
        body = $"search \"{escaped}\"; fields {IgdbFields}; limit 5;";
        var json = await PostIgdbAsync(body, token, cancellationToken).ConfigureAwait(false);
        if (json is null)
            return null;
        return IgdbParser.BestMatch(game.Title, IgdbParser.ParseGames(json));
    }

    private async Task<string?> PostIgdbAsync(string body, string token, CancellationToken cancellationToken)
    {
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, "https://api.igdb.com/v4/games");
            request.Headers.Add("Client-ID", _igdbClientId);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            request.Content = new StringContent(body, Encoding.UTF8, "text/plain");
            using var response = await _http.SendAsync(request, cancellationToken).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
                return null;
            return await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException
            || ex is TaskCanceledException && !cancellationToken.IsCancellationRequested)
        {
            return null;
        }
    }

    private async Task<string?> GetIgdbAccessTokenAsync(CancellationToken cancellationToken)
    {
        if (!HasIgdb)
            return null;
        if (!string.IsNullOrWhiteSpace(_igdbAccessToken) && DateTimeOffset.UtcNow < _igdbTokenExpiresAt)
            return _igdbAccessToken;

        await _igdbTokenGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (!string.IsNullOrWhiteSpace(_igdbAccessToken) && DateTimeOffset.UtcNow < _igdbTokenExpiresAt)
                return _igdbAccessToken;
            using var content = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["client_id"] = _igdbClientId!,
                ["client_secret"] = _igdbClientSecret!,
                ["grant_type"] = "client_credentials",
            });
            using var response = await _http.PostAsync("https://id.twitch.tv/oauth2/token", content, cancellationToken).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
                return null;
            var json = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            using var document = JsonDocument.Parse(json);
            var token = document.RootElement.TryGetProperty("access_token", out var tokenProperty)
                ? tokenProperty.GetString()
                : null;
            if (string.IsNullOrWhiteSpace(token))
                return null;
            var expiresIn = document.RootElement.TryGetProperty("expires_in", out var expiresProperty)
                && expiresProperty.ValueKind == JsonValueKind.Number
                ? expiresProperty.GetInt64()
                : 3600;
            _igdbAccessToken = token;
            _igdbTokenExpiresAt = DateTimeOffset.UtcNow.AddSeconds(Math.Max(60, expiresIn - 300));
            return token;
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or JsonException
            || ex is TaskCanceledException && !cancellationToken.IsCancellationRequested)
        {
            return null;
        }
        finally
        {
            _igdbTokenGate.Release();
        }
    }

    public string ImportLocalArtwork(Guid gameId, string sourceFile, string slot)
    {
        var ext = Path.GetExtension(sourceFile);
        if (string.IsNullOrWhiteSpace(ext))
            ext = ".png";
        var stamp = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var destination = Path.Combine(_cacheDirectory, $"{gameId:N}-{slot}-{stamp}{ext.ToLowerInvariant()}");
        File.Copy(sourceFile, destination, overwrite: true);
        return destination;
    }

    public string ImportArtworkBytes(Guid gameId, byte[] bytes, string extension, string slot)
    {
        var ext = extension.StartsWith('.') ? extension.ToLowerInvariant() : "." + extension.ToLowerInvariant();
        var stamp = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var destination = Path.Combine(_cacheDirectory, $"{gameId:N}-{slot}-{stamp}{ext}");
        File.WriteAllBytes(destination, bytes);
        return destination;
    }

    private async Task FillByNameAsync(
        LibraryRepository library,
        IEnumerable<GameRecord> games,
        Action<GameRecord> updated,
        CancellationToken cancellationToken)
    {
        foreach (var game in games)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (game.MetadataLocked)
                continue;
            if (!string.IsNullOrWhiteSpace(game.PlatformAppId))
                continue;
            if (!string.IsNullOrWhiteSpace(game.CoverPath) && !string.IsNullOrWhiteSpace(game.LogoPath))
                continue;
            if (!_attempted.Add("name:" + game.Id.ToString("N")))
                continue;

            var appId = SteamCoverLookup.DirectAppId(game.Title, game.InstallPath) ?? await SearchAppIdAsync(game, cancellationToken).ConfigureAwait(false);
            if (appId is not null)
            {
                await SaveSteamArtAsync(library, game, appId, updated, cancellationToken).ConfigureAwait(false);
                await Task.Delay(250, cancellationToken).ConfigureAwait(false);
                continue;
            }

            if (!string.IsNullOrWhiteSpace(game.CoverPath))
                continue;

            var stem = game.Id.ToString("N");
            var direct = SteamCoverLookup.DirectImage(game.Title);
            string? cover = null;
            if (direct is not null)
                cover = await DownloadFirstAsync([direct], stem + "-cover", cancellationToken).ConfigureAwait(false);
            // No matched art: leave the cover empty here — the icon-cover
            // fallback phase (after SteamGridDB/Wikidata) renders the game's
            // own exe icon at cover proportions instead of a raw square icon.
            if (cover is null)
                continue;
            library.UpdateArtwork(game.Id, game.Genre, cover, null, replaceCover: true, replaceHero: false);
            var fresh = library.Get(game.Id);
            if (fresh is not null)
                updated(fresh);
        }
    }

    private async Task<string?> SearchAppIdAsync(GameRecord game, CancellationToken cancellationToken)
    {
        SteamCoverLookup.StoreHit? best = null;
        var bestRank = 0;
        var context = SteamCoverLookup.Key(game.Title + " " + game.InstallPath);
        foreach (var query in SteamCoverLookup.SearchQueries(game.Title, game.InstallPath))
        {
            foreach (var hit in await SearchStoreAsync(query, cancellationToken).ConfigureAwait(false))
            {
                var nameKey = SteamCoverLookup.Key(hit.Name);
                var contained = nameKey.Length >= 3 && context.Contains(nameKey, StringComparison.Ordinal) ? nameKey.Length : 0;
                var rank = hit.Score * 1000 + contained;
                if (rank > bestRank)
                {
                    best = hit;
                    bestRank = rank;
                }
            }

            await Task.Delay(200, cancellationToken).ConfigureAwait(false);
        }

        return best?.AppId;
    }

    private async Task<List<SteamCoverLookup.StoreHit>> SearchStoreAsync(string query, CancellationToken cancellationToken)
    {
        var found = new List<SteamCoverLookup.StoreHit>();
        try
        {
            var parsed = (await SearchCommunityAsync(query, cancellationToken).ConfigureAwait(false))
                .Select(hit => (hit.AppId, hit.Name, Type: "app"))
                .ToList();
            var hit = SteamCoverLookup.Best(query, parsed);
            if (hit is not null)
                found.Add(hit.Value);
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or JsonException || ex is TaskCanceledException && !cancellationToken.IsCancellationRequested)
        {
        }

        return found;
    }

    private async Task SaveSteamArtAsync(
        LibraryRepository library,
        GameRecord game,
        string appId,
        Action<GameRecord> updated,
        CancellationToken cancellationToken)
    {
        var genre = game.Genre;
        string? summary = null;
        string? developer = null;
        int? releaseYear = null;
        if (genre == Genre.Uncategorized || string.IsNullOrWhiteSpace(game.Summary)
            || string.IsNullOrWhiteSpace(game.Developer) || game.ReleaseYear is null)
        {
            try
            {
                var details = await FetchDetailsAsync(appId, cancellationToken).ConfigureAwait(false);
                if (genre == Genre.Uncategorized && details.Genre != Genre.Uncategorized)
                    genre = details.Genre;
                summary = details.Summary;
                developer = details.Developer;
                releaseYear = details.ReleaseYear;
            }
            catch (Exception ex) when (ex is HttpRequestException or IOException or JsonException || ex is TaskCanceledException && !cancellationToken.IsCancellationRequested)
            {
            }
        }

        var cover = await DownloadFirstAsync(CoverUrls(appId), $"{appId}-cover", cancellationToken).ConfigureAwait(false);
        var hero = await DownloadFirstAsync(HeroUrls(appId), $"{appId}-hero", cancellationToken).ConfigureAwait(false);
        var logo = await DownloadFirstAsync(LogoUrls(appId), $"{appId}-logo", cancellationToken).ConfigureAwait(false);
        if (cover is null && hero is null && logo is null && genre == game.Genre && summary is null
            && developer is null && releaseYear is null)
            return;
        library.UpdateArtwork(
            game.Id,
            genre,
            cover,
            hero,
            replaceCover: cover is not null && (string.IsNullOrWhiteSpace(game.CoverPath) || IconCoverGenerator.IsGeneratedIconCover(game.CoverPath)),
            replaceHero: hero is not null && (string.IsNullOrWhiteSpace(game.HeroPath) || IconCoverGenerator.IsGeneratedIconHero(game.HeroPath)),
            summary: summary,
            logoPath: logo,
            replaceLogo: logo is not null);
        if (developer is not null || releaseYear is not null)
            library.UpdateExternalMetadata(game.Id, developer: developer, releaseYear: releaseYear);
        var fresh = library.Get(game.Id);
        if (fresh is not null)
            updated(fresh);
    }

    private async Task<List<(string AppId, string Name, string? Icon)>> SearchCommunityAsync(string query, CancellationToken cancellationToken)
    {
        var found = new List<(string AppId, string Name, string? Icon)>();
        var url = "https://steamcommunity.com/actions/SearchApps/" + Uri.EscapeDataString(query.Trim());
        using var document = JsonDocument.Parse(await _http.GetStringAsync(url, cancellationToken).ConfigureAwait(false));
        if (document.RootElement.ValueKind != JsonValueKind.Array)
            return found;

        foreach (var item in document.RootElement.EnumerateArray())
        {
            var id = item.TryGetProperty("appid", out var idProperty)
                ? idProperty.ValueKind == JsonValueKind.Number ? idProperty.GetInt64().ToString() : idProperty.GetString()
                : null;
            var name = item.TryGetProperty("name", out var nameProperty) ? nameProperty.GetString() : null;
            var icon = item.TryGetProperty("icon", out var iconProperty) ? iconProperty.GetString() : null;
            if (string.IsNullOrWhiteSpace(id) || string.IsNullOrWhiteSpace(name))
                continue;
            found.Add((id, name, icon));
            if (found.Count >= 10)
                break;
        }

        return found;
    }

    private readonly record struct StoreDetails(Genre Genre, string? Summary, string? Developer, int? ReleaseYear);

    private static StoreDetails ParseStoreDetails(JsonElement data)
    {
        var labels = new List<string>();
        CollectLabels(data, "genres", labels);
        CollectLabels(data, "categories", labels);
        string? summary = null;
        if (data.TryGetProperty("short_description", out var description) && description.ValueKind == JsonValueKind.String)
            summary = CleanSummary(description.GetString());
        string? developer = null;
        if (data.TryGetProperty("developers", out var developers) && developers.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in developers.EnumerateArray())
            {
                if (item.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(item.GetString()))
                {
                    developer = item.GetString()?.Trim();
                    break;
                }
            }
        }

        int? releaseYear = null;
        if (data.TryGetProperty("release_date", out var release) && release.ValueKind == JsonValueKind.Object
            && release.TryGetProperty("date", out var date) && date.ValueKind == JsonValueKind.String)
            releaseYear = MetadataDateParser.ParseReleaseYear(date.GetString());
        return new StoreDetails(GenreMapper.FromLabels(labels), summary, developer, releaseYear);
    }

    private async Task<StoreDetails> FetchDetailsAsync(string appId, CancellationToken cancellationToken)
    {
        var url = $"https://store.steampowered.com/api/appdetails?appids={Uri.EscapeDataString(appId)}&l=schinese";
        using var document = JsonDocument.Parse(await _http.GetStringAsync(url, cancellationToken).ConfigureAwait(false));
        if (!document.RootElement.TryGetProperty(appId, out var entry))
            return new StoreDetails(Genre.Uncategorized, null, null, null);
        if (!entry.TryGetProperty("success", out var success) || success.ValueKind != JsonValueKind.True)
            return new StoreDetails(Genre.Uncategorized, null, null, null);
        if (!entry.TryGetProperty("data", out var data))
            return new StoreDetails(Genre.Uncategorized, null, null, null);

        return ParseStoreDetails(data);
    }

    private static string? CleanSummary(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return null;
        var stripped = Regex.Replace(text, "<.*?>", " ");
        stripped = WebUtility.HtmlDecode(stripped).Replace('\r', ' ').Replace('\n', ' ');
        stripped = Regex.Replace(stripped, "\\s+", " ").Trim();
        if (stripped.Length == 0)
            return null;
        return stripped.Length > 180 ? stripped[..177].TrimEnd() + "…" : stripped;
    }

    private static IEnumerable<string> CoverUrls(string appId)
    {
        yield return $"https://cdn.akamai.steamstatic.com/steam/apps/{appId}/library_600x900.jpg";
        yield return $"https://cdn.cloudflare.steamstatic.com/steam/apps/{appId}/library_600x900.jpg";
        yield return $"https://cdn.akamai.steamstatic.com/steam/apps/{appId}/header.jpg";
    }

    private static IEnumerable<string> HeroUrls(string appId)
    {
        yield return $"https://cdn.akamai.steamstatic.com/steam/apps/{appId}/library_hero.jpg";
        yield return $"https://cdn.cloudflare.steamstatic.com/steam/apps/{appId}/library_hero.jpg";
        yield return $"https://cdn.akamai.steamstatic.com/steam/apps/{appId}/header.jpg";
    }

    private static IEnumerable<string> LogoUrls(string appId)
    {
        yield return $"https://cdn.akamai.steamstatic.com/steam/apps/{appId}/logo.png";
        yield return $"https://cdn.cloudflare.steamstatic.com/steam/apps/{appId}/logo.png";
        yield return $"https://cdn.akamai.steamstatic.com/steam/apps/{appId}/library_logo.png";
        yield return $"https://cdn.cloudflare.steamstatic.com/steam/apps/{appId}/library_logo.png";
    }

    private async Task<string?> DownloadFirstAsync(IEnumerable<string> urls, string fileStem, CancellationToken cancellationToken)
    {
        foreach (var url in urls)
        {
            var extension = ".jpg";
            if (Uri.TryCreate(url, UriKind.Absolute, out var uri))
            {
                var fromPath = Path.GetExtension(uri.AbsolutePath);
                if (fromPath is ".jpg" or ".jpeg" or ".png" or ".webp")
                    extension = fromPath;
            }

            var destination = Path.Combine(_cacheDirectory, fileStem + extension);
            if (File.Exists(destination) && new FileInfo(destination).Length > 0 && IsImageFile(destination))
                return destination;

            try
            {
                var bytes = await _http.GetByteArrayAsync(url, cancellationToken).ConfigureAwait(false);
                if (bytes.Length is 0 or > 8 * 1024 * 1024 || !IsImage(bytes))
                    continue;
                await File.WriteAllBytesAsync(destination, bytes, cancellationToken).ConfigureAwait(false);
                return destination;
            }
            catch (Exception ex) when (ex is HttpRequestException or IOException || ex is TaskCanceledException && !cancellationToken.IsCancellationRequested)
            {
            }
        }

        return null;
    }

    private static bool IsImageFile(string path)
    {
        try
        {
            using var stream = File.OpenRead(path);
            var header = new byte[12];
            return stream.Read(header, 0, header.Length) >= 4 && IsImage(header);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static bool IsImage(byte[] bytes)
        => bytes.Length >= 4 && (
            (bytes[0] == 0xFF && bytes[1] == 0xD8)
            || (bytes[0] == 0x89 && bytes[1] == 0x50)
            || (bytes[0] == (byte)'R' && bytes[1] == (byte)'I'));

    private static void CollectLabels(JsonElement data, string property, List<string> labels)
    {
        if (!data.TryGetProperty(property, out var array) || array.ValueKind != JsonValueKind.Array)
            return;
        foreach (var item in array.EnumerateArray())
        {
            if (item.TryGetProperty("description", out var description) && description.ValueKind == JsonValueKind.String)
            {
                var text = description.GetString();
                if (!string.IsNullOrWhiteSpace(text))
                    labels.Add(text);
            }
        }
    }
}
