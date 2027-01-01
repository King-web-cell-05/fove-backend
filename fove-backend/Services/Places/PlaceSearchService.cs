using System.Globalization;
using System.Text.Json;
using fove_backend.DTOs.Places;
using Microsoft.Extensions.Caching.Memory;

namespace fove_backend.Services.Places;

/// <summary>
/// Place names from Photon, a free search over OpenStreetMap data. Photon only
/// sees this server, never which user is searching.
/// Every method returns null when the service cannot answer right now.
/// </summary>
public class PlaceSearchService(
    HttpClient http,
    IMemoryCache cache,
    ILogger<PlaceSearchService> logger)
{
    private const int MaxResults = 6;
    private static readonly TimeSpan CacheTime = TimeSpan.FromHours(1);

    public async Task<IReadOnlyList<PlaceResult>?> SearchAsync(
        string text,
        CancellationToken cancellationToken)
    {
        var search = text.Trim().ToLowerInvariant();
        var key = $"places:{search}";
        if (cache.TryGetValue(key, out IReadOnlyList<PlaceResult>? cached))
        {
            return cached;
        }

        // The box also covers parts of the neighbouring countries, so ask for
        // more than needed and keep only Nigeria.
        var features = await FetchAsync(
            $"api/?q={Uri.EscapeDataString(search)}&limit=15&lang=en&bbox=2.5,4,15,14",
            cancellationToken);
        if (features is null)
        {
            return null;
        }

        // Houses without a name only help someone who typed a number
        var wantsNumber = search.Any(char.IsAsciiDigit);
        IReadOnlyList<PlaceResult> places = [.. features
            .Where(feature => feature.Properties.Countrycode == "NG")
            .Select(feature => (
                Name: string.IsNullOrWhiteSpace(feature.Properties.Name)
                    ? wantsNumber ? Address(feature.Properties) : null
                    : feature.Properties.Name,
                feature.Properties,
                feature.Geometry.Coordinates))
            .Where(place => place.Name is not null)
            .Select(place => new PlaceResult(
                place.Name!,
                Describe(
                    place.Properties with { Street = Address(place.Properties) ?? place.Properties.Street },
                    place.Name!),
                place.Coordinates[1],
                place.Coordinates[0]))
            // A long road is stored in many pieces with the same name
            .DistinctBy(place => (place.Name, place.Detail))
            .Take(MaxResults)];

        cache.Keep(key, places, CacheTime);
        return places;
    }

    public async Task<PlaceName?> NameAsync(
        double latitude,
        double longitude,
        CancellationToken cancellationToken)
    {
        // Four decimals is about 11 metres
        var lat = latitude.ToString("F4", CultureInfo.InvariantCulture);
        var lng = longitude.ToString("F4", CultureInfo.InvariantCulture);
        var key = $"place-name:{lat},{lng}";
        if (cache.TryGetValue(key, out PlaceName? cached))
        {
            return cached;
        }

        var features = await FetchAsync(
            $"reverse?lat={lat}&lon={lng}&lang=en",
            cancellationToken);
        if (features is null)
        {
            return null;
        }

        var nearest = features.FirstOrDefault()?.Properties;
        // The road matters more here than whichever shop stands beside it
        var name = nearest is null
            ? null
            : nearest.OsmKey == "highway" && nearest.OsmValue != "bus_stop"
                ? nearest.Name ?? nearest.Street
                : nearest.Street ?? nearest.Locality ?? nearest.District
                    ?? nearest.City ?? nearest.Name;

        var result = new PlaceName(name, name is null ? null : Describe(nearest!, name));
        cache.Keep(key, result, CacheTime);
        return result;
    }

    /// <summary>The town or area around a spot, or null when unknown.</summary>
    public async Task<string?> TownAsync(
        double latitude,
        double longitude,
        CancellationToken cancellationToken)
    {
        // Two decimals is about 1 km
        var lat = latitude.ToString("F2", CultureInfo.InvariantCulture);
        var lng = longitude.ToString("F2", CultureInfo.InvariantCulture);
        var key = $"town:{lat},{lng}";
        if (cache.TryGetValue(key, out string? cached))
        {
            return cached;
        }

        var features = await FetchAsync($"reverse?lat={lat}&lon={lng}&lang=en", cancellationToken);
        if (features is null)
        {
            return null;
        }

        var place = features.FirstOrDefault()?.Properties;
        var town = place?.City ?? place?.District ?? place?.Locality ?? place?.County;
        cache.Keep(key, town, CacheTime);
        return town;
    }

    /// <summary>The Nigerian state around a spot, or null when unknown.</summary>
    public async Task<string?> StateAsync(
        double latitude,
        double longitude,
        CancellationToken cancellationToken)
    {
        var lat = latitude.ToString("F4", CultureInfo.InvariantCulture);
        var lng = longitude.ToString("F4", CultureInfo.InvariantCulture);
        var features = await FetchAsync($"reverse?lat={lat}&lon={lng}&lang=en", cancellationToken);
        var place = features?.FirstOrDefault()?.Properties;
        return place?.Countrycode == "NG" ? NigerianStates.Find(place.State) : null;
    }

    /// <summary>For example "10 Allen Avenue", or null when the number or road is unknown.</summary>
    private static string? Address(Properties place)
    {
        if (string.IsNullOrWhiteSpace(place.Housenumber) || string.IsNullOrWhiteSpace(place.Street))
        {
            return null;
        }

        // Some people put the whole address into the road
        return char.IsAsciiDigit(place.Street[0])
            ? place.Street
            : $"{place.Housenumber} {place.Street}";
    }

    private static string Describe(Properties place, string name) =>
        string.Join(", ", new[] { place.Street, place.District, place.City, place.State }
            .Where(part => !string.IsNullOrWhiteSpace(part) && part != name)
            .Distinct());

    private async Task<Feature[]?> FetchAsync(string path, CancellationToken cancellationToken)
    {
        try
        {
            var answer = await http.GetFromJsonAsync<Answer>(
                path,
                PlaceJson.Options,
                cancellationToken);
            return answer?.Features ?? throw new JsonException("The place answer was incomplete.");
        }
        catch (Exception exception) when (PlaceJson.IsFailure(exception, cancellationToken))
        {
            logger.LogWarning("Places could not be fetched: {Reason}.", PlaceJson.Reason(exception));
            return null;
        }
    }

    private sealed record Answer(Feature[]? Features);

    private sealed record Feature(Properties Properties, Geometry Geometry);

    // Longitude first, then latitude
    private sealed record Geometry(double[] Coordinates);

    private sealed record Properties(
        string? Name,
        string? Housenumber,
        string? Street,
        string? Locality,
        string? District,
        string? City,
        string? County,
        string? State,
        string? Countrycode,
        string? OsmKey,
        string? OsmValue);
}

internal static class PlaceJson
{
    public static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower
    };

    /// <summary>For the log. Shows if a service refused us (403, 429) or did not answer.</summary>
    public static string Reason(Exception exception) =>
        exception is HttpRequestException { StatusCode: { } status }
            ? $"it answered {(int)status}"
            : exception.GetType().Name;

    public static bool IsFailure(Exception exception, CancellationToken cancellationToken) =>
        exception is HttpRequestException or JsonException
        || (exception is OperationCanceledException && !cancellationToken.IsCancellationRequested);
}
