using System.Net;
using System.Text.Json;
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

    public SteamMetadataClient(string cacheDirectory)
    {
        _cacheDirectory = cacheDirectory;
        Directory.CreateDirectory(cacheDirectory);
        _http.DefaultRequestHeaders.UserAgent.ParseAdd("GameLauncher/1.0");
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
            var needCover = string.IsNullOrWhiteSpace(game.CoverPath) || ImageSize.IsWide(game.CoverPath);
            var needHero = string.IsNullOrWhiteSpace(game.HeroPath) || string.Equals(game.HeroPath, game.CoverPath, StringComparison.OrdinalIgnoreCase);
            var needLogo = string.IsNullOrWhiteSpace(game.LogoPath);
            var needGenre = game.Genre == Genre.Uncategorized;
            var needSummary = string.IsNullOrWhiteSpace(game.Summary);
            if (!needCover && !needHero && !needLogo && !needGenre && !needSummary)
                continue;
            if (!_attempted.Add(game.PlatformAppId))
                continue;

            var genre = game.Genre;
            string? summary = null;
            if (needGenre || needSummary)
            {
                try
                {
                    var details = await FetchDetailsAsync(game.PlatformAppId, cancellationToken).ConfigureAwait(false);
                    if (needGenre && details.Genre != Genre.Uncategorized)
                        genre = details.Genre;
                    if (needSummary)
                        summary = details.Summary;
                }
                catch (Exception ex) when (ex is HttpRequestException or IOException or JsonException)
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

            if (cover is null && hero is null && logo is null && genre == game.Genre && summary is null)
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
            var fresh = library.Get(game.Id);
            if (fresh is not null)
                updated(fresh);

            await Task.Delay(250, cancellationToken).ConfigureAwait(false);
        }

        await FillByNameAsync(library, games, updated, cancellationToken).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<SteamCandidate>> SearchCandidatesAsync(string query, CancellationToken cancellationToken)
    {
        var results = new List<SteamCandidate>();
        if (string.IsNullOrWhiteSpace(query))
            return results;

        try
        {
            var url = "https://store.steampowered.com/api/storesearch/?l=schinese&cc=cn&term=" + Uri.EscapeDataString(query.Trim());
            using var document = JsonDocument.Parse(await _http.GetStringAsync(url, cancellationToken).ConfigureAwait(false));
            if (!document.RootElement.TryGetProperty("items", out var items) || items.ValueKind != JsonValueKind.Array)
                return results;

            foreach (var item in items.EnumerateArray())
            {
                if (!item.TryGetProperty("id", out var idProp) || !item.TryGetProperty("name", out var nameProp))
                    continue;
                var id = idProp.ValueKind == JsonValueKind.Number ? idProp.GetInt64().ToString() : idProp.GetString();
                var name = nameProp.GetString();
                var tiny = item.TryGetProperty("tiny_image", out var imgProp) ? imgProp.GetString() : null;
                if (string.IsNullOrWhiteSpace(id) || string.IsNullOrWhiteSpace(name))
                    continue;
                results.Add(new SteamCandidate(id, name, tiny));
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
        try
        {
            var details = await FetchDetailsAsync(appId, cancellationToken).ConfigureAwait(false);
            if (details.Genre != Genre.Uncategorized)
                genre = details.Genre;
            summary = details.Summary;
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or JsonException)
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
        return library.Get(game.Id);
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
            cover ??= IconImage.ExtractBest(game.InstallPath, Path.Combine(_cacheDirectory, stem + "-icon.png"));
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
            var url = "https://store.steampowered.com/api/storesearch/?l=english&cc=us&term=" + Uri.EscapeDataString(query);
            using var document = JsonDocument.Parse(await _http.GetStringAsync(url, cancellationToken).ConfigureAwait(false));
            if (!document.RootElement.TryGetProperty("items", out var items) || items.ValueKind != JsonValueKind.Array)
                return found;
            var parsed = new List<(string AppId, string Name, string Type)>();
            foreach (var item in items.EnumerateArray())
            {
                if (!item.TryGetProperty("id", out var idProperty) || !item.TryGetProperty("name", out var nameProperty))
                    continue;
                var id = idProperty.ValueKind == JsonValueKind.Number ? idProperty.GetInt64().ToString() : idProperty.GetString();
                var name = nameProperty.GetString();
                var type = item.TryGetProperty("type", out var typeProperty) ? typeProperty.GetString() : "app";
                if (string.IsNullOrWhiteSpace(id) || string.IsNullOrWhiteSpace(name))
                    continue;
                parsed.Add((id, name, type ?? "app"));
            }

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
        if (genre == Genre.Uncategorized || string.IsNullOrWhiteSpace(game.Summary))
        {
            try
            {
                var details = await FetchDetailsAsync(appId, cancellationToken).ConfigureAwait(false);
                if (genre == Genre.Uncategorized && details.Genre != Genre.Uncategorized)
                    genre = details.Genre;
                summary = details.Summary;
            }
            catch (Exception ex) when (ex is HttpRequestException or IOException or JsonException)
            {
            }
        }

        var cover = await DownloadFirstAsync(CoverUrls(appId), $"{appId}-cover", cancellationToken).ConfigureAwait(false);
        var hero = await DownloadFirstAsync(HeroUrls(appId), $"{appId}-hero", cancellationToken).ConfigureAwait(false);
        var logo = await DownloadFirstAsync(LogoUrls(appId), $"{appId}-logo", cancellationToken).ConfigureAwait(false);
        if (cover is null && hero is null && logo is null && genre == game.Genre && summary is null)
            return;
        library.UpdateArtwork(
            game.Id,
            genre,
            cover,
            hero,
            replaceCover: cover is not null && string.IsNullOrWhiteSpace(game.CoverPath),
            replaceHero: hero is not null && string.IsNullOrWhiteSpace(game.HeroPath),
            summary: summary,
            logoPath: logo,
            replaceLogo: logo is not null);
        var fresh = library.Get(game.Id);
        if (fresh is not null)
            updated(fresh);
    }

    private readonly record struct StoreDetails(Genre Genre, string? Summary);

    private async Task<StoreDetails> FetchDetailsAsync(string appId, CancellationToken cancellationToken)
    {
        var url = $"https://store.steampowered.com/api/appdetails?appids={Uri.EscapeDataString(appId)}&l=schinese";
        using var document = JsonDocument.Parse(await _http.GetStringAsync(url, cancellationToken).ConfigureAwait(false));
        if (!document.RootElement.TryGetProperty(appId, out var entry))
            return new StoreDetails(Genre.Uncategorized, null);
        if (!entry.TryGetProperty("success", out var success) || success.ValueKind != JsonValueKind.True)
            return new StoreDetails(Genre.Uncategorized, null);
        if (!entry.TryGetProperty("data", out var data))
            return new StoreDetails(Genre.Uncategorized, null);

        var labels = new List<string>();
        CollectLabels(data, "genres", labels);
        CollectLabels(data, "categories", labels);
        string? summary = null;
        if (data.TryGetProperty("short_description", out var description) && description.ValueKind == JsonValueKind.String)
            summary = CleanSummary(description.GetString());
        return new StoreDetails(GenreMapper.FromLabels(labels), summary);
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
