using System.ComponentModel.DataAnnotations;
using fove_backend.DTOs.Places;
using fove_backend.Models;

namespace fove_backend.DTOs.Hazards;

/// <summary>
/// What any signed-in user may know about a hazard. Titles, descriptions,
/// photos and reporters are left out, because reports arrive unchecked.
/// </summary>
/// <param name="OwnReportId">Set only when the person asking reported it.</param>
/// <param name="StillThere">People who said that it is still there.</param>
/// <param name="Gone">People who said that it is fixed.</param>
/// <param name="MayBeFixed">Enough people say so to doubt it. Staff have not confirmed it.</param>
/// <param name="MyAnswer">What the person asking said: still there, gone, or nothing yet.</param>
public record MapHazard(
    Guid Id,
    string Category,
    HazardSeverity Severity,
    HazardStage Stage,
    string? RoadName,
    double Latitude,
    double Longitude,
    DateTimeOffset ReportedAt,
    Guid? OwnReportId,
    int ReportCount = 1,
    int StillThere = 0,
    int Gone = 0,
    bool MayBeFixed = false,
    bool? MyAnswer = null);

public class SameHazardQuery : LocationQuery
{
    [Required]
    public int? CategoryId { get; set; }
}

/// <summary>A hazard that may be the one someone is about to report.</summary>
public record NearbyHazard(
    Guid Id,
    string Category,
    HazardSeverity Severity,
    HazardStage Stage,
    string? RoadName,
    int DistanceMetres,
    int ReportCount,
    DateTimeOffset ReportedAt,
    Guid? OwnReportId);

public class ConfirmationRequest
{
    [Required]
    public bool? StillThere { get; set; }
}

public record ConfirmationResponse(int StillThere, int Gone, bool MayBeFixed);

/// <param name="Truncated">True when the area has more hazards than were sent.</param>
public record MapResponse(IReadOnlyList<MapHazard> Hazards, bool Truncated);
