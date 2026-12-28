using System.ComponentModel.DataAnnotations;
using fove_backend.DTOs.Places;

namespace fove_backend.DTOs.Trips;

public enum TripMode
{
    Car,
    Bus,
    Motorcycle,
    Bicycle,
    Walk
}

public class TripRequest
{
    [Required]
    public LocationQuery? From { get; set; }

    [Required]
    public LocationQuery? To { get; set; }

    [Required]
    [EnumDataType(typeof(TripMode))]
    public TripMode? Mode { get; set; }

    /// <summary>One of the routes from an earlier answer. Without it, the recommended one.</summary>
    [MaxLength(32)]
    public string? RouteId { get; set; }
}
