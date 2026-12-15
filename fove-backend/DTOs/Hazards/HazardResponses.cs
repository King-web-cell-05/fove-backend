using fove_backend.Models;

namespace fove_backend.DTOs.Hazards;

/// <summary>
/// What any signed-in user may know about a hazard. Titles, descriptions,
/// photos and reporters are left out, because reports arrive unchecked.
/// </summary>
/// <param name="OwnReportId">Set only when the person asking reported it.</param>
public record MapHazard(
    Guid Id,
    string Category,
    HazardSeverity Severity,
    HazardStage Stage,
    string? RoadName,
    double Latitude,
    double Longitude,
    DateTimeOffset ReportedAt,
    Guid? OwnReportId);

/// <param name="Truncated">True when the area has more hazards than were sent.</param>
public record MapResponse(IReadOnlyList<MapHazard> Hazards, bool Truncated);
