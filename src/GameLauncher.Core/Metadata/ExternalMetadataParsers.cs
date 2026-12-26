using System.Text.Json;
using GameLauncher.Core.Scanning;

namespace GameLauncher.Core.Metadata;

/// <summary>One SteamGridDB game reference (their internal grid id, not a Steam appid).</summary>
public sealed record SteamGridGame(string Id, string Name)
{
    /// <summary>Release year when the provider included a release timestamp.</summary>
    public int? ReleaseYear { get; init; }
}

/// <summary>One artwork image from SteamGridDB (cover grid, hero, or logo share this shape).</summary>
public sealed record SteamGridImage(string Url, string? ThumbUrl, int Score, string? Style);

/// <summary>One IGDB game match.</summary>
public sealed record IgdbGame(
    string Id,
    string Name,
    string? Summary,
    IReadOnlyList<string> GenreLabels,
    string? Developer,
    int? ReleaseYear,
    string? CoverImageId,
    IReadOnlyList<string> ArtworkImageIds);

/// <summary>
/// Pure JSON parsers for the SteamGridDB v2 and IGDB v4 APIs. Kept free of
/// HTTP so they can be unit-tested against recorded payloads; the network
/// calls live in <see cref="SteamMetadataClient"/>.
/// </summary>
internal static class SteamGridDbParser
{
    public static IReadOnlyList<SteamGridGame> ParseGames(string json)
    {
        var results = new List<SteamGridGame>();
        using var document = JsonDocument.Parse(json);
        if (!TryGetDataArray(document.RootElement, out var data))
            return results;
        foreach (var item in data.EnumerateArray())
        {
            var id = ReadId(item);
            var name = ReadString(item, "name");
            if (string.IsNullOrWhiteSpace(id) || string.IsNullOrWhiteSpace(name))
                continue;
            int? releaseYear = null;
            if (item.TryGetProperty("release_date", out var releaseProperty) && releaseProperty.ValueKind == JsonValueKind.Number)
            {
                var year = DateTimeOffset.FromUnixTimeSeconds(releaseProperty.GetInt64()).Year;
                if (year is > 1900 and < 2100)
                    releaseYear = year;
            }

            results.Add(new SteamGridGame(id, name) { ReleaseYear = releaseYear });
        }

        return results;
    }

    /// <summary>
    /// Parses the keyless public-assets payload (POST /api/public/search/assets).
    /// Server order is preserved (it already ranks by score); NSFW, deleted and
    /// animated entries are dropped so a webm never lands in a cover slot.
    /// </summary>
    public static IReadOnlyList<SteamGridImage> ParsePublicAssets(string json)
    {
        var results = new List<SteamGridImage>();
        using var document = JsonDocument.Parse(json);
        if (document.RootElement.ValueKind != JsonValueKind.Object
            || !document.RootElement.TryGetProperty("data", out var data)
            || data.ValueKind != JsonValueKind.Object
            || !data.TryGetProperty("assets", out var assets)
            || assets.ValueKind != JsonValueKind.Array)
            return results;
        foreach (var item in assets.EnumerateArray())
        {
            var url = ReadString(item, "url");
            if (string.IsNullOrWhiteSpace(url))
                continue;
            if (IsTrue(item, "nsfw") || IsTrue(item, "is_deleted") || IsTrue(item, "is_animated"))
                continue;
            var mime = ReadString(item, "mime");
            if (mime is not null && (mime.Contains("video", StringComparison.OrdinalIgnoreCase) || mime.Contains("webm", StringComparison.OrdinalIgnoreCase)))
                continue;
            var score = item.TryGetProperty("upvotes", out var upvotes) && upvotes.ValueKind == JsonValueKind.Number
                ? upvotes.GetInt32()
                : 0;
            results.Add(new SteamGridImage(url, ReadString(item, "thumb"), score, ReadString(item, "style")));
        }

        return results;
    }

    private static bool IsTrue(JsonElement item, string property)
        => item.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.True;

    public static IReadOnlyList<SteamGridImage> ParseImages(string json)
    {
        var results = new List<SteamGridImage>();
        using var document = JsonDocument.Parse(json);
        if (!TryGetDataArray(document.RootElement, out var data))
            return results;
        foreach (var item in data.EnumerateArray())
        {
            var url = ReadString(item, "url");
            if (string.IsNullOrWhiteSpace(url))
                continue;
            var score = item.TryGetProperty("score", out var scoreProperty) && scoreProperty.ValueKind == JsonValueKind.Number
                ? scoreProperty.GetInt32()
                : 0;
            results.Add(new SteamGridImage(
                url,
                ReadString(item, "thumb"),
                score,
                ReadString(item, "style")));
        }

        return results
            .OrderByDescending(image => image.Score)
            .ThenBy(image => image.Url.Length)
            .ToList();
    }

    /// <summary>Picks the best artwork, preferring non-anime styles when scores tie-ish.</summary>
    public static SteamGridImage? BestImage(IReadOnlyList<SteamGridImage> images)
    {
        if (images.Count == 0)
            return null;
        var preferred = images.FirstOrDefault(image =>
            !string.Equals(image.Style, "anime", StringComparison.OrdinalIgnoreCase)
            && !string.Equals(image.Style, "blurred", StringComparison.OrdinalIgnoreCase));
        return preferred ?? images[0];
    }

    private static bool TryGetDataArray(JsonElement root, out JsonElement data)
    {
        data = default;
        if (root.ValueKind != JsonValueKind.Object)
            return false;
        if (!root.TryGetProperty("data", out var property) || property.ValueKind != JsonValueKind.Array)
            return false;
        data = property;
        return true;
    }

    private static string? ReadId(JsonElement item)
    {
        if (!item.TryGetProperty("id", out var id))
            return null;
        return id.ValueKind == JsonValueKind.Number ? id.GetInt64().ToString() : id.GetString();
    }

    private static string? ReadString(JsonElement item, string property)
        => item.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;
}

internal static class IgdbParser
{
    public static IReadOnlyList<IgdbGame> ParseGames(string json)
    {
        var results = new List<IgdbGame>();
        using var document = JsonDocument.Parse(json);
        if (document.RootElement.ValueKind != JsonValueKind.Array)
            return results;
        foreach (var item in document.RootElement.EnumerateArray())
        {
            var id = item.TryGetProperty("id", out var idProperty)
                ? idProperty.ValueKind == JsonValueKind.Number ? idProperty.GetInt64().ToString() : idProperty.GetString()
                : null;
            var name = ReadString(item, "name");
            if (string.IsNullOrWhiteSpace(id) || string.IsNullOrWhiteSpace(name))
                continue;

            var genres = new List<string>();
            if (item.TryGetProperty("genres", out var genreArray) && genreArray.ValueKind == JsonValueKind.Array)
            {
                foreach (var genre in genreArray.EnumerateArray())
                {
                    var label = ReadString(genre, "name");
                    if (!string.IsNullOrWhiteSpace(label))
                        genres.Add(label);
                }
            }

            string? developer = null;
            if (item.TryGetProperty("involved_companies", out var companies) && companies.ValueKind == JsonValueKind.Array)
            {
                string? firstCompany = null;
                foreach (var company in companies.EnumerateArray())
                {
                    var companyName = company.TryGetProperty("company", out var companyProperty)
                        ? ReadString(companyProperty, "name")
                        : null;
                    if (string.IsNullOrWhiteSpace(companyName))
                        continue;
                    firstCompany ??= companyName;
                    var isDeveloper = company.TryGetProperty("developer", out var developerProperty)
                        && developerProperty.ValueKind == JsonValueKind.True;
                    if (isDeveloper)
                    {
                        developer = companyName;
                        break;
                    }
                }

                developer ??= firstCompany;
            }

            int? releaseYear = null;
            if (item.TryGetProperty("first_release_date", out var releaseProperty) && releaseProperty.ValueKind == JsonValueKind.Number)
            {
                var year = DateTimeOffset.FromUnixTimeSeconds(releaseProperty.GetInt64()).Year;
                if (year is > 1900 and < 2100)
                    releaseYear = year;
            }

            string? coverId = null;
            if (item.TryGetProperty("cover", out var cover) && cover.ValueKind == JsonValueKind.Object)
                coverId = ReadString(cover, "image_id");

            var artworks = new List<string>();
            if (item.TryGetProperty("artworks", out var artworkArray) && artworkArray.ValueKind == JsonValueKind.Array)
            {
                foreach (var artwork in artworkArray.EnumerateArray())
                {
                    var artworkId = ReadString(artwork, "image_id");
                    if (!string.IsNullOrWhiteSpace(artworkId))
                        artworks.Add(artworkId);
                }
            }

            results.Add(new IgdbGame(
                id,
                name,
                ReadString(item, "summary"),
                genres,
                developer,
                releaseYear,
                coverId,
                artworks));
        }

        return results;
    }

    /// <summary>
    /// Picks the strongest name match using the same scorer as Steam search
    /// (92+ required), preferring exact token-set matches. IGDB search is
    /// fuzzy, so we never trust result order alone.
    /// </summary>
    public static IgdbGame? BestMatch(string title, IReadOnlyList<IgdbGame> candidates)
    {
        IgdbGame? best = null;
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

    public static string CoverUrl(string imageId) => $"https://images.igdb.com/igdb/image/upload/t_cover_1080p/{imageId}.jpg";

    public static string ArtworkUrl(string imageId) => $"https://images.igdb.com/igdb/image/upload/t_1080p/{imageId}.jpg";

    private static string? ReadString(JsonElement item, string property)
        => item.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;
}

/// <summary>Extracts a release year from free-form store dates ("2022 年 2 月 24 日", "Feb 25, 2022").</summary>
internal static class MetadataDateParser
{
    public static int? ParseReleaseYear(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return null;
        var match = System.Text.RegularExpressions.Regex.Match(text, @"(?<!\d)(?:19|20)\d{2}(?!\d)");
        return match.Success && int.TryParse(match.Value, out var year) ? year : null;
    }
}

// ---- Keyless Wikidata / Wikipedia ----

public sealed record WikidataCandidate(string Id, string Label, string? Description);

public sealed record WikidataEntityInfo(
    IReadOnlyList<string> DeveloperIds,
    IReadOnlyList<string> GenreIds,
    int? ReleaseYear,
    string? ZhWikiTitle,
    string? EnWikiTitle);

public sealed record WikiSummaryInfo(string? Title, string? Extract, string? ImageUrl);

internal static class WikidataParser
{
    public static IReadOnlyList<WikidataCandidate> ParseSearch(string json)
    {
        var results = new List<WikidataCandidate>();
        using var document = JsonDocument.Parse(json);
        if (document.RootElement.ValueKind != JsonValueKind.Object
            || !document.RootElement.TryGetProperty("search", out var search)
            || search.ValueKind != JsonValueKind.Array)
            return results;
        foreach (var item in search.EnumerateArray())
        {
            var id = ReadString(item, "id");
            var label = ReadString(item, "label");
            if (string.IsNullOrWhiteSpace(id) || string.IsNullOrWhiteSpace(label))
                continue;
            results.Add(new WikidataCandidate(id, label, ReadString(item, "description")));
        }

        return results;
    }

    /// <summary>
    /// Chooses a search hit: strongly prefer a name-score match whose
    /// description says it's a game (rejects e.g. a film with the same name);
    /// otherwise accept the top game-described hit only when the English and
    /// Chinese searches agree on it (cross-language consensus rescues
    /// simplified-Chinese titles, whose labels are often traditional).
    /// </summary>
    public static WikidataCandidate? BestMatch(
        string title,
        IReadOnlyList<WikidataCandidate> english,
        IReadOnlyList<WikidataCandidate> chinese)
    {
        static bool IsGame(WikidataCandidate candidate)
            => candidate.Description?.Contains("game", StringComparison.OrdinalIgnoreCase) == true;
        static WikidataCandidate? FirstGame(IReadOnlyList<WikidataCandidate> list)
            => list.FirstOrDefault(IsGame);

        WikidataCandidate? best = null;
        var bestScore = 0;
        foreach (var candidate in english.Concat(chinese))
        {
            if (!IsGame(candidate))
                continue;
            var score = SteamCoverLookup.Score(title, candidate.Label);
            if (score > bestScore)
            {
                best = candidate;
                bestScore = score;
            }
        }

        if (bestScore >= 92)
            return best;

        var englishFirst = FirstGame(english);
        var chineseFirst = FirstGame(chinese);
        if (englishFirst is not null && chineseFirst is not null
            && string.Equals(englishFirst.Id, chineseFirst.Id, StringComparison.Ordinal))
            return englishFirst;
        return null;
    }

    public static WikidataEntityInfo? ParseEntity(string json, string qid)
    {
        using var document = JsonDocument.Parse(json);
        if (document.RootElement.ValueKind != JsonValueKind.Object
            || !document.RootElement.TryGetProperty("entities", out var entities)
            || entities.ValueKind != JsonValueKind.Object
            || !entities.TryGetProperty(qid, out var entity)
            || entity.ValueKind != JsonValueKind.Object)
            return null;

        var claims = entity.TryGetProperty("claims", out var claimsProperty) && claimsProperty.ValueKind == JsonValueKind.Object
            ? claimsProperty
            : default;

        int? releaseYear = null;
        foreach (var claim in ClaimValues(claims, "P577"))
        {
            // "+2022-02-25T00:00:00Z" — earliest publication claim wins.
            if (claim.ValueKind == JsonValueKind.Object
                && claim.TryGetProperty("time", out var time)
                && time.ValueKind == JsonValueKind.String
                && MetadataDateParser.ParseReleaseYear(time.GetString()) is { } year)
                releaseYear = releaseYear is null ? year : Math.Min(releaseYear.Value, year);
        }

        string? Sitelink(string key)
            => entity.TryGetProperty("sitelinks", out var sitelinks)
                && sitelinks.ValueKind == JsonValueKind.Object
                && sitelinks.TryGetProperty(key, out var link)
                ? ReadString(link, "title")
                : null;

        return new WikidataEntityInfo(
            ClaimValues(claims, "P178").Select(ValueId).Where(id => id is not null).Select(id => id!).ToList(),
            ClaimValues(claims, "P136").Select(ValueId).Where(id => id is not null).Select(id => id!).ToList(),
            releaseYear,
            Sitelink("zhwiki"),
            Sitelink("enwiki"));
    }

    /// <summary>Parses wbgetentities label payloads into id → (zh, en).</summary>
    public static IReadOnlyDictionary<string, (string? Zh, string? En)> ParseLabels(string json)
    {
        var results = new Dictionary<string, (string?, string?)>(StringComparer.Ordinal);
        using var document = JsonDocument.Parse(json);
        if (document.RootElement.ValueKind != JsonValueKind.Object
            || !document.RootElement.TryGetProperty("entities", out var entities)
            || entities.ValueKind != JsonValueKind.Object)
            return results;
        foreach (var entity in entities.EnumerateObject())
        {
            string? Label(string language)
                => entity.Value.TryGetProperty("labels", out var labels)
                    && labels.ValueKind == JsonValueKind.Object
                    && labels.TryGetProperty(language, out var label)
                    ? ReadString(label, "value")
                    : null;
            results[entity.Name] = (Label("zh"), Label("en"));
        }

        return results;
    }

    private static IEnumerable<JsonElement> ClaimValues(JsonElement claims, string property)
    {
        if (claims.ValueKind != JsonValueKind.Object
            || !claims.TryGetProperty(property, out var list)
            || list.ValueKind != JsonValueKind.Array)
            yield break;
        foreach (var claim in list.EnumerateArray())
        {
            if (claim.ValueKind == JsonValueKind.Object
                && claim.TryGetProperty("mainsnak", out var mainsnak)
                && mainsnak.ValueKind == JsonValueKind.Object
                && mainsnak.TryGetProperty("datavalue", out var datavalue)
                && datavalue.ValueKind == JsonValueKind.Object
                && datavalue.TryGetProperty("value", out var value))
                yield return value;
        }
    }

    private static string? ValueId(JsonElement value)
        => value.ValueKind == JsonValueKind.Object ? ReadString(value, "id") : null;

    private static string? ReadString(JsonElement item, string property)
        => item.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;
}

internal static class WikipediaSummaryParser
{
    public static WikiSummaryInfo? Parse(string json)
    {
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object)
            return null;
        // Successful summaries carry "type":"standard" — only reject actual
        // error payloads ({"type":".../errors/not_found", ...} or {"error": {...}}).
        if (root.TryGetProperty("error", out _))
            return null;
        if (root.TryGetProperty("type", out var typeProperty) && typeProperty.ValueKind == JsonValueKind.String
            && typeProperty.GetString()?.Contains("error", StringComparison.OrdinalIgnoreCase) == true)
            return null;
        string? Read(string property)
            => root.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.String
                ? value.GetString()
                : null;
        string? image = null;
        if (root.TryGetProperty("originalimage", out var original) && original.ValueKind == JsonValueKind.Object)
            image = ReadStringDirect(original, "source");
        if (string.IsNullOrWhiteSpace(image)
            && root.TryGetProperty("thumbnail", out var thumbnail) && thumbnail.ValueKind == JsonValueKind.Object)
            image = ReadStringDirect(thumbnail, "source");
        if (!string.IsNullOrWhiteSpace(image))
        {
            var queryIndex = image.IndexOf('?');
            if (queryIndex > 0)
                image = image[..queryIndex];
        }

        return new WikiSummaryInfo(Read("title"), Read("extract"), image);
    }

    private static string? ReadStringDirect(JsonElement item, string property)
        => item.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;
}

/// <summary>Genre hinting from IGDB labels reuses the Steam label mapper priorities.</summary>
internal static class ExternalGenreHint
{
    public static GameLauncher.Core.Models.Genre FromIgdbLabels(IEnumerable<string> labels)
        => GenreMapper.FromLabels(labels);
}
