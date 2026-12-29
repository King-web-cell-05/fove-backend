using fove_backend.DTOs.Hazards;
using fove_backend.DTOs.Weather;

namespace fove_backend.DTOs.Trips;

/// <param name="Minutes">Time on the road. It does not include live traffic, waiting or stops.</param>
/// <param name="Shape">The line to draw, as an encoded polyline with six decimals.</param>
/// <param name="Roads">The named roads used most, longest first.</param>
/// <param name="Hazards">Open hazards on or beside the route, in the order they are reached.</param>
/// <param name="WeatherIncomplete">True when the weather is missing for part of the route.</param>
/// <param name="RouteId">Which of the routes this answer is about.</param>
/// <param name="Routes">Up to three ways to go, the recommended one first.</param>
/// <param name="RouteReason">Why that one is recommended. Null when there is only one.</param>
/// <param name="LeaveTip">A later start that may avoid dangerous weather. Null when there is none to suggest.</param>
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
    TripReport Report,
    string RouteId,
    IReadOnlyList<RouteOption> Routes,
    string? RouteReason,
    string? LeaveTip);

/// <summary>One way to go, with enough to compare it and draw it.</summary>
/// <param name="Via">The longest road that only this route uses, when it has a name.</param>
/// <param name="Hazards">Open hazards on the way that people reported.</param>
/// <param name="Severe">How many of them are high or critical.</param>
/// <param name="Verified">How many of them were checked by an admin.</param>
/// <param name="Weather">The worst weather expected on the way. Null when it is not known for every route.</param>
/// <param name="WeatherLevel">How careful a driver should be in it.</param>
public record RouteOption(
    string Id,
    double Minutes,
    double Km,
    string Shape,
    string? Via,
    int Hazards,
    int Severe,
    int Verified,
    bool Recommended,
    bool Fastest,
    bool FewestHazards,
    WeatherCondition? Weather,
    DrivingLevel? WeatherLevel);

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

/// <param name="RainExpected">True for a flood where heavy rain is expected before the traveller gets there.</param>
public record TripHazard(double AtKm, MapHazard Hazard, bool RainExpected = false);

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
