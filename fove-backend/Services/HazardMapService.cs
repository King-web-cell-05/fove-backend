using fove_backend.Data;
using fove_backend.DTOs.Hazards;
using fove_backend.Models;
using Microsoft.EntityFrameworkCore;

namespace fove_backend.Services;

public class HazardMapService(AppDbContext db)
{
    public const int MaxHazards = 500;

    private static readonly HazardStatus[] Reported =
        [HazardStatus.Submitted, HazardStatus.UnderReview, HazardStatus.FurtherInspection];

    private static readonly HazardStatus[] Verified =
        [HazardStatus.Verified, HazardStatus.InProgress];

    /// <summary>Every status of a hazard that drivers may still meet.</summary>
    public static readonly HazardStatus[] Open = [.. Reported, .. Verified];

    public async Task<MapResponse> FindAsync(
        MapQuery query,
        string userId,
        CancellationToken cancellationToken,
        int max = MaxHazards)
    {
        // Rejected reports are in none of these groups, so they never appear.
        HazardStatus[] statuses = query.Stage switch
        {
            HazardStage.Reported => Reported,
            HazardStage.Verified => Verified,
            HazardStage.Resolved => [HazardStatus.Resolved],
            _ => Open
        };

        var hazards = db.Hazards.Where(hazard =>
            statuses.Contains(hazard.Status)
            && hazard.Latitude >= query.South && hazard.Latitude <= query.North
            && hazard.Longitude >= query.West && hazard.Longitude <= query.East);

        if (query.CategoryId is { } categoryId)
        {
            hazards = hazards.Where(hazard => hazard.CategoryId == categoryId);
        }

        if (query.Severity is { } severity)
        {
            hazards = hazards.Where(hazard => hazard.Severity == severity);
        }

        // Ask for one extra, which shows whether anything was left out.
        var found = await hazards
            .OrderByDescending(hazard => hazard.Id)
            .Take(max + 1)
            .Select(hazard => new
            {
                hazard.Id,
                Category = hazard.Category.Name,
                hazard.Severity,
                hazard.Status,
                hazard.RoadName,
                hazard.Latitude,
                hazard.Longitude,
                hazard.CreatedAt,
                OwnReportId = hazard.Reports
                    .Where(report => report.ReporterId == userId)
                    .OrderBy(report => report.Id)
                    .Select(report => (Guid?)report.Id)
                    .FirstOrDefault(),
                ReportCount = hazard.Reports.Count,
                StillThere = hazard.Confirmations.Count(answer => answer.StillThere),
                Gone = hazard.Confirmations.Count(answer => !answer.StillThere),
                MyAnswer = hazard.Confirmations
                    .Where(answer => answer.UserId == userId)
                    .Select(answer => (bool?)answer.StillThere)
                    .FirstOrDefault()
            })
            .ToListAsync(cancellationToken);

        return new MapResponse(
            [.. found.Take(max).Select(hazard => new MapHazard(
                hazard.Id,
                hazard.Category,
                hazard.Severity,
                StageOf(hazard.Status),
                hazard.RoadName,
                hazard.Latitude,
                hazard.Longitude,
                hazard.CreatedAt,
                hazard.OwnReportId,
                hazard.ReportCount,
                hazard.StillThere,
                hazard.Gone,
                HazardCrowdService.MayBeFixed(hazard.StillThere, hazard.Gone),
                hazard.MyAnswer))],
            Truncated: found.Count > max);
    }

    public static HazardStage StageOf(HazardStatus status) =>
        Reported.Contains(status) ? HazardStage.Reported
        : Verified.Contains(status) ? HazardStage.Verified
        : HazardStage.Resolved;
}
