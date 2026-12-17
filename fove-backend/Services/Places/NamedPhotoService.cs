using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using fove_backend.DTOs.Places;
using fove_backend.Services.Trips;
using Microsoft.Extensions.Caching.Memory;

namespace fove_backend.Services.Places;

/// <summary>
/// Photos of one place or road, from Wikimedia Commons. A photo counts only if
/// its title contains the whole name, because searching by position alone
/// mostly finds people and events.
/// </summary>
public partial class NamedPhotoService(
    HttpClient http,
    IMemoryCache cache,
    ILogger<NamedPhotoService> logger)
{
    private const int MaxPhotos = 6;
    private const double TooFarKm = 60;
    private static readonly TimeSpan CacheTime = TimeSpan.FromHours(24);
    private static readonly TurnTaker Turns = new(TimeSpan.FromSeconds(1));

    /// <summary>Returns null when the photos cannot be fetched right now.</summary>
    public async Task<IReadOnlyList<NamedPhoto>?> FindAsync(
        string name,
        double latitude,
        double longitude,
        CancellationToken cancellationToken)
    {
        // Also removes quotes, which have a meaning in the search
        var clean = Spaces().Replace(NotInNames().Replace(name, " "), " ").Trim();
        if (RoadCode().IsMatch(clean) || clean.Count(char.IsLetter) < 4)
        {
            return [];
        }

        var key = string.Create(
            CultureInfo.InvariantCulture,
            $"named-photos:{clean.ToLowerInvariant()}:{latitude:F0},{longitude:F0}");
        if (cache.TryGetValue(key, out IReadOnlyList<NamedPhoto>? cached))
        {
            return cached;
        }

        try
        {
            var pages = await SearchAsync(clean, cancellationToken);
            IReadOnlyList<NamedPhoto> photos = [.. pages
                // "Allen Avenue" is more about the road than "Shop beside Allen Avenue"
                .OrderBy(page => page.Title.Length)
                .ThenBy(page => page.Index)
                .Where(page => WikimediaFiles.IsPhoto(page.Title)
                    && !Drawing().IsMatch(page.Title)
                    && page.Imageinfo is { Length: > 0 }
                    // Many towns have a road with the same name
                    && (page.Coordinates is not { Length: > 0 } spots
                        || RouteLine.Distance(latitude, longitude, spots[0].Lat, spots[0].Lon) < TooFarKm))
                .Select(page => (
                    Title: Path.GetFileNameWithoutExtension(page.Title["File:".Length..]),
                    File: WikimediaFiles.Credit(page.Imageinfo![0])))
                .Where(photo => photo.File is not null)
                // A series has the same title with another number
                .DistinctBy(photo => Digits().Replace(photo.Title, "").Trim())
                .Take(MaxPhotos)
                .Select(photo => new NamedPhoto(
                    photo.Title,
                    photo.File!.ImageUrl,
                    photo.File.SourceUrl,
                    photo.File.Author,
                    photo.File.License,
                    photo.File.LicenseUrl))];
            cache.Keep(key, photos, CacheTime);
            return photos;
        }
        catch (Exception exception) when (PlaceJson.IsFailure(exception, cancellationToken))
        {
            logger.LogWarning(
                "Named photos could not be fetched: {Reason}.",
                PlaceJson.Reason(exception));
            return null;
        }
    }

    private async Task<WikimediaFiles.Page[]> SearchAsync(
        string name,
        CancellationToken cancellationToken)
    {
        var search = Uri.EscapeDataString($"intitle:\"{name}\" Nigeria filetype:bitmap");
        Task<WikimediaFiles.Page[]> Ask() => WikimediaFiles.QueryAsync(
            http,
            $"generator=search&gsrnamespace=6&gsrlimit=50&gsrsearch={search}"
            + $"&prop=imageinfo%7Ccoordinates&colimit=50&{WikimediaFiles.ImageInfoQuery}",
            cancellationToken);

        for (var attempt = 1; ; attempt++)
        {
            try
            {
                return await Turns.RunAsync(Ask, cancellationToken);
            }
            catch (JsonException) when (attempt < 3)
            {
                // The search often says it is too busy and works a moment later
                await Task.Delay(TimeSpan.FromSeconds(attempt), cancellationToken);
            }
        }
    }

    [GeneratedRegex(@"[^\p{L}\p{M}\p{N}'.-]+")]
    private static partial Regex NotInNames();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Spaces();

    [GeneratedRegex(@"[\d\s().-]+$")]
    private static partial Regex Digits();

    [GeneratedRegex(
        @"\b(elevation|section|floor plan|site plan|plan|drawing|sketch|blueprint|designed by)\b",
        RegexOptions.IgnoreCase)]
    private static partial Regex Drawing();

    // Such as A5 or F266, which nobody writes on a photo
    [GeneratedRegex(@"^[A-Z]{1,3}\s?\d+$")]
    private static partial Regex RoadCode();
}
