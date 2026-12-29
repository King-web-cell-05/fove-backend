using System.ComponentModel.DataAnnotations;
using fove_backend.DTOs.Places;
using fove_backend.DTOs.Weather;

namespace fove_backend.DTOs.Trips;

/// <summary>Someone who is travelling asks what is new on the rest of the way.</summary>
public class AheadRequest
{
    [Required]
    public LocationQuery? From { get; set; }

    [Required]
    public LocationQuery? To { get; set; }

    [Required]
    [EnumDataType(typeof(TripMode))]
    public TripMode? Mode { get; set; }

    /// <summary>The rest of the route, as an encoded polyline with six decimals.</summary>
    [Required]
    [MaxLength(100_000)]
    public string? Shape { get; set; }

    /// <summary>The planned time for the rest of the route.</summary>
    [Required]
    [Range(0.1, 10_000)]
    public double? Minutes { get; set; }

    /// <summary>The direction of travel, from 0 for north. It avoids routes that start with a U-turn.</summary>
    [Range(0, 360)]
    public double? Heading { get; set; }

    /// <summary>Hazards the traveller was told about, so that nothing is news twice.</summary>
    [MaxLength(1000)]
    public Guid[] Known { get; set; } = [];

    /// <summary>The worst weather the traveller was told about.</summary>
    [EnumDataType(typeof(DrivingLevel))]
    public DrivingLevel KnownWeather { get; set; }
}

/// <param name="Hazards">Open hazards on the rest of the route, in the order they are reached.</param>
/// <param name="WeatherLevel">The worst weather on the rest of the route.</param>
/// <param name="News">New severe hazards or dangerous weather. Null when there is nothing new.</param>
/// <param name="Offer">Only with news, and only when another route is clearly better.</param>
public record AheadResponse(
    IReadOnlyList<TripHazard> Hazards,
    DrivingLevel WeatherLevel,
    string? News,
    RouteOffer? Offer);

/// <summary>Another way to go. The traveller decides.</summary>
public record RouteOffer(TripResponse Trip, string Reason);
