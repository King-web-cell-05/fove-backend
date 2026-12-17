using System.Globalization;
using fove_backend.DTOs.Places;
using Microsoft.Extensions.Caching.Memory;

namespace fove_backend.Services.Places;

/// <summary>
/// Photos of places that have a Wikipedia article. Searching all photos by
/// location would also return private events and portraits of people.
/// </summary>
public class PlacePhotoService(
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
            cache.Keep(key, photos, CacheTime);
            return photos;
        }
        catch (Exception exception) when (PlaceJson.IsFailure(exception, cancellationToken))
        {
            logger.LogWarning(
                "Place photos could not be fetched: {Reason}.",
                PlaceJson.Reason(exception));
            return null;
        }
    }

    private async Task<IReadOnlyList<PlacePhoto>> FetchAsync(
        string lat,
        string lng,
        CancellationToken cancellationToken)
    {
        var articles = (await WikimediaFiles.QueryAsync(
                http,
                $"generator=geosearch&ggscoord={lat}%7C{lng}&ggsradius=10000&ggslimit=50"
                + "&prop=pageimages%7Ccoordinates&piprop=name&pilimit=50&pilicense=free"
                + "&colimit=50",
                cancellationToken))
            .Where(page => page.Pageimage is not null
                && page.Coordinates is { Length: > 0 }
                && WikimediaFiles.IsPhoto(page.Pageimage))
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
        var files = (await WikimediaFiles.QueryAsync(
                http,
                $"titles={Uri.EscapeDataString(titles)}&prop=imageinfo&{WikimediaFiles.ImageInfoQuery}",
                cancellationToken))
            .Where(page => page.Imageinfo is { Length: > 0 })
            .ToDictionary(page => page.Title, page => page.Imageinfo![0]);

        var photos = new List<PlacePhoto>();
        foreach (var article in articles)
        {
            var title = $"File:{article.Pageimage!.Replace('_', ' ')}";
            if (!files.TryGetValue(title, out var info)
                || WikimediaFiles.Credit(info) is not { } file)
            {
                continue;
            }

            photos.Add(new PlacePhoto(
                article.Title,
                $"https://en.wikipedia.org/wiki/{Uri.EscapeDataString(article.Title.Replace(' ', '_'))}",
                file.ImageUrl,
                file.SourceUrl,
                file.Author,
                file.License,
                file.LicenseUrl,
                article.Coordinates![0].Lat,
                article.Coordinates[0].Lon));
        }

        return photos;
    }

}
