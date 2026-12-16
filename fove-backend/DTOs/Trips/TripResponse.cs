using fove_backend.DTOs.Hazards;
using fove_backend.DTOs.Weather;

namespace fove_backend.DTOs.Trips;

/// <param name="Minutes">Time on the road. It does not include live traffic, waiting or stops.</param>
/// <param name="Shape">The line to draw, as an encoded polyline with six decimals.</param>
/// <param name="Roads">The named roads used most, longest first.</param>
/// <param name="Hazards">Open hazards on or beside the route, in the order they are reached.</param>
/// <param name="WeatherIncomplete">True when the weather is missing for part of the route.</param>
public record TripResponse(
    TripMode Mode,
    double Minutes,
    double Km,
    DateTimeOffset LeaveAt,
    DateTimeOffset ArriveAt,
    string Shape,
    IReadOnlyList<RoadPart> Roads,
    IReadOnlyList<TripStep> Steps,
    IReadOnlyList<TripHazard> Hazards,
    IReadOnlyList<TripWeather> Weather,
    bool WeatherIncomplete,
    TripReport Report);

/// <summary>One named road, with a spot about halfway along it.</summary>
public record RoadPart(string Name, double Km, double Latitude, double Longitude);

/// <summary>One instruction, such as "Turn left onto Long Road."</summary>
/// <param name="Km">From this instruction to the next one.</param>
/// <param name="Minutes">From this instruction to the next one.</param>
/// <param name="ShapeIndex">The point of the decoded shape where it applies, from 0.</param>
public record TripStep(string Text, double Km, double Minutes, int ShapeIndex, TurnKind Turn);

/// <summary>Which arrow to show beside an instruction.</summary>
public enum TurnKind
{
    Start,
    Straight,
    SlightLeft,
    Left,
    SharpLeft,
    SlightRight,
    Right,
    SharpRight,
    UTurn,
    Roundabout,
    Merge,
    Ferry,
    Arrive
}

public record TripHazard(double AtKm, MapHazard Hazard);

/// <summary>
/// The weather at one point. When <paramref name="WholeDay"/> is true the hour was
/// too far ahead, so this is the forecast for that day and some facts are missing.
/// </summary>
/// <param name="Town">The town around this point, when the map knows it.</param>
/// <param name="Level">How careful a driver should be in this weather.</param>
public record TripWeather(
    double AtKm,
    string? Town,
    DateTimeOffset Time,
    WeatherCondition Condition,
    double TemperatureC,
    double? FeelsLikeC,
    int? RainChance,
    double RainMm,
    double? WindKmh,
    double GustsKmh,
    double? VisibilityKm,
    int? Humidity,
    bool WholeDay,
    DrivingLevel Level);

/// <summary>Made by fixed rules. No warning never means that a road is safe.</summary>
public record TripReport(DrivingLevel Level, IReadOnlyList<TripFinding> Findings);

public record TripFinding(DrivingLevel Level, string Text);
