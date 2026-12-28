using System.ComponentModel.DataAnnotations;
using fove_backend.DTOs.Places;
using fove_backend.DTOs.Trips;

namespace fove_backend.DTOs.Saved;

public class SavePlaceRequest : LocationQuery
{
    [Required(ErrorMessage = "Give this place a name.")]
    [StringLength(40, ErrorMessage = "Use 40 characters or fewer.")]
    public string Label { get; set; } = string.Empty;

    [Required]
    [StringLength(200)]
    public string PlaceName { get; set; } = string.Empty;
}

public class NamedPoint : LocationQuery
{
    [Required]
    [StringLength(200)]
    public string Name { get; set; } = string.Empty;
}

public class SaveTripRequest
{
    [Required(ErrorMessage = "Give this trip a name.")]
    [StringLength(100, ErrorMessage = "Use 100 characters or fewer.")]
    public string Name { get; set; } = string.Empty;

    [Required]
    public NamedPoint? From { get; set; }

    [Required]
    public NamedPoint? To { get; set; }

    [Required]
    [EnumDataType(typeof(TripMode))]
    public TripMode? Mode { get; set; }

    /// <summary>The route the person chose. Alerts watch this road.</summary>
    [MaxLength(32)]
    public string? RouteId { get; set; }

    public bool Alerts { get; set; }
}

public class TripAlertsRequest
{
    [Required]
    public bool? Alerts { get; set; }
}

public record SavedPlaceResponse(
    Guid Id,
    string Label,
    string PlaceName,
    double Latitude,
    double Longitude);

public record SavedPoint(string Name, double Latitude, double Longitude);

public record SavedTripResponse(
    Guid Id,
    string Name,
    SavedPoint From,
    SavedPoint To,
    TripMode Mode,
    bool Alerts);
