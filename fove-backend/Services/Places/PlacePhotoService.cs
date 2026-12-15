using System.Globalization;
using System.Net;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using fove_backend.DTOs.Places;
using Microsoft.Extensions.Caching.Memory;

namespace fove_backend.Services.Places;

/// <summary>
/// Photos of places that have a Wikipedia article. Searching all photos by
/// location would also return private events and portraits of people.
/// </summary>
public partial class PlacePhotoService(
    HttpClient http,
    IMemoryCache cache,
    ILogger<PlacePhotoService> logger)
{
    private const int MaxPhotos = 8;
    private static readonly TimeSpan CacheTime = TimeSpan.FromHours(12);

    /// <summary>Returns null when the photos cannot be fetched right now.</summary>
    public async Task<IReadOnlyList<PlacePhoto>?> NearAsync(
        double latitude,
        double longitude,
        CancellationToken cancellationToken)
    {
        // Two decimals is about 1 km, so nearby taps share one answer
        var lat = latitude.ToString("F2", CultureInfo.InvariantCulture);
        var lng = longitude.ToString("F2", CultureInfo.InvariantCulture);
        var key = $"place-photos:{lat},{lng}";
        if (cache.TryGetValue(key, out IReadOnlyList<PlacePhoto>? cached))
        {
            return cached;
        }

        try
        {
            var photos = await FetchAsync(lat, lng, cancellationToken);
            cache.Set(key, photos, CacheTime);
            return photos;
        }
        catch (Exception exception) when (PlaceJson.IsFailure(exception, cancellationToken))
        {
            logger.LogWarning(
                "Place photos could not be fetched: {Reason}.",
                exception.GetType().Name);
            return null;
        }
    }

    private async Task<IReadOnlyList<PlacePhoto>> FetchAsync(
        string lat,
        string lng,
        CancellationToken cancellationToken)
    {
        var articles = (await QueryAsync(
                $"generator=geosearch&ggscoord={lat}%7C{lng}&ggsradius=10000&ggslimit=50"
                + "&prop=pageimages%7Ccoordinates&piprop=name&pilimit=50&pilicense=free"
                + "&colimit=50",
                cancellationToken))
            .Where(page => page.Pageimage is not null
                && page.Coordinates is { Length: > 0 }
                && IsPhoto(page.Pageimage))
            .OrderBy(page => page.Index)
            .DistinctBy(page => page.Pageimage)
            .Take(MaxPhotos)
            .ToList();

        if (articles.Count == 0)
        {
            return [];
        }

        // A second question, because only the file itself knows its author
        var titles = string.Join('|', articles.Select(page => $"File:{page.Pageimage}"));
        var files = (await QueryAsync(
                $"titles={Uri.EscapeDataString(titles)}&prop=imageinfo&iiprop=url%7Cextmetadata"
                + "&iiurlwidth=640&iiextmetadatafilter=Artist%7CLicenseShortName%7CLicenseUrl",
                cancellationToken))
            .Where(page => page.Imageinfo is { Length: > 0 })
            .ToDictionary(page => page.Title, page => page.Imageinfo![0]);

        var photos = new List<PlacePhoto>();
        foreach (var article in articles)
        {
            var title = $"File:{article.Pageimage!.Replace('_', ' ')}";
            if (!files.TryGetValue(title, out var file)
                || file.Extmetadata?.LicenseShortName?.Value is not { Length: > 0 } license
                || !IsWikimedia(file.Thumburl)
                || !IsWikimedia(file.Descriptionurl))
            {
                // Without a licence we may not show it
                continue;
            }

            var author = PlainText(file.Extmetadata.Artist?.Value);
            var licenseUrl = file.Extmetadata.LicenseUrl?.Value;
            photos.Add(new PlacePhoto(
                article.Title,
                $"https://en.wikipedia.org/wiki/{Uri.EscapeDataString(article.Title.Replace(' ', '_'))}",
                file.Thumburl!,
                file.Descriptionurl!,
                author.Length > 0 ? author : "Unknown author",
                license,
                IsHttps(licenseUrl) ? licenseUrl : null,
                article.Coordinates![0].Lat,
                article.Coordinates[0].Lon));
        }

        return photos;
    }

    private async Task<Page[]> QueryAsync(string query, CancellationToken cancellationToken)
    {
        var answer = await http.GetFromJsonAsync<Answer>(
            $"w/api.php?action=query&format=json&formatversion=2&{query}",
            JsonSerializerOptions.Web,
            cancellationToken);

        // A place without any articles has no "query" at all
        return answer?.Error is null
            ? answer?.Query?.Pages ?? []
            : throw new JsonException("The photo service refused the question.");
    }

    private static bool IsPhoto(string file) =>
        Path.GetExtension(file).ToLowerInvariant() is ".jpg" or ".jpeg"
        && !NotAPlace().IsMatch(file);

    private static bool IsHttps(string? url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps;

    private static bool IsWikimedia(string? url) =>
        IsHttps(url) && new Uri(url!).Host.EndsWith(".wikimedia.org", StringComparison.Ordinal);

    // The author is sent as HTML. Only the text of it leaves this class.
    private static string PlainText(string? html)
    {
        var text = WebUtility.HtmlDecode(Tag().Replace(html ?? "", "")).Trim();
        return text.Length > 80 ? $"{text[..80]}…" : text;
    }

    [GeneratedRegex("<[^>]*>")]
    private static partial Regex Tag();

    [GeneratedRegex(
        @"(^|[^a-z])(map|logo|emblem|seal|flag|coat|crest|badge|plaque|portrait)([^a-z]|$)",
        RegexOptions.IgnoreCase)]
    private static partial Regex NotAPlace();

    private sealed record Answer(Result? Query, JsonElement? Error);

    private sealed record Result(Page[]? Pages);

    private sealed record Page(
        string Title,
        int Index,
        string? Pageimage,
        Coordinate[]? Coordinates,
        ImageInfo[]? Imageinfo);

    private sealed record Coordinate(double Lat, double Lon);

    private sealed record ImageInfo(
        string? Thumburl,
        string? Descriptionurl,
        Metadata? Extmetadata);

    private sealed record Metadata(
        [property: JsonPropertyName("Artist")] Text? Artist,
        [property: JsonPropertyName("LicenseShortName")] Text? LicenseShortName,
        [property: JsonPropertyName("LicenseUrl")] Text? LicenseUrl);

    private sealed record Text(string? Value);
}
