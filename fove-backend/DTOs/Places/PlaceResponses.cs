using System.ComponentModel.DataAnnotations;

namespace fove_backend.DTOs.Places;

public class PlaceSearchQuery
{
    [Required]
    [StringLength(100, MinimumLength = 2)]
    public string Q { get; set; } = string.Empty;
}

public class NamedPhotoQuery : LocationQuery
{
    [Required]
    [StringLength(100, MinimumLength = 2)]
    public string Name { get; set; } = string.Empty;
}

/// <param name="Detail">Where it is, for example "Ikeja, Lagos".</param>
public record PlaceResult(string Name, string Detail, double Latitude, double Longitude);

/// <summary>Both are null when the map data has no name for the spot.</summary>
public record PlaceName(string? Name, string? Detail);

/// <summary>A photo of a known place nearby, with the credit its licence asks for.</summary>
public record PlacePhoto(
    string Title,
    string ArticleUrl,
    string ImageUrl,
    string SourceUrl,
    string Author,
    string License,
    string? LicenseUrl,
    double Latitude,
    double Longitude);

/// <summary>A photo whose title contains the name that was asked for.</summary>
public record NamedPhoto(
    string Title,
    string ImageUrl,
    string SourceUrl,
    string Author,
    string License,
    string? LicenseUrl);
