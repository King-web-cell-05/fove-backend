using fove_backend.Data;
using fove_backend.DTOs.Hazards;
using fove_backend.Models;
using fove_backend.Services.Trips;
using Microsoft.EntityFrameworkCore;

namespace fove_backend.Services;

public enum ConfirmStatus
{
    Saved,
    NotFound,
    Closed
}

/// <summary>What people tell us together: the same hazard twice, or that it is fixed.</summary>
public class HazardCrowdService(AppDbContext db, TimeProvider clock)
{
    /// <summary>Pins are placed by hand or phone GPS, so the same hole is never on the same spot.</summary>
    public const double SameHazardKm = 0.1;

    private const int MaxMatches = 3;

    /// <summary>Open hazards of the same kind that may be the one being reported.</summary>
    public async Task<IReadOnlyList<NearbyHazard>> FindSameAsync(
        double latitude,
        double longitude,
        int categoryId,
        string userId,
        CancellationToken cancellationToken)
    {
        // A box first, which the database can do. The exact distance comes after.
        const double north = SameHazardKm / 111;
        var east = north / Math.Cos(latitude * Math.PI / 180);

        var found = await db.Hazards
            .Where(hazard => hazard.CategoryId == categoryId
                && HazardMapService.Open.Contains(hazard.Status)
                && hazard.Latitude >= latitude - north && hazard.Latitude <= latitude + north
                && hazard.Longitude >= longitude - east && hazard.Longitude <= longitude + east)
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
                ReportCount = hazard.Reports.Count,
                OwnReportId = hazard.Reports
                    .Where(report => report.ReporterId == userId)
                    .OrderBy(report => report.Id)
                    .Select(report => (Guid?)report.Id)
                    .FirstOrDefault()
            })
            .ToListAsync(cancellationToken);

        return [.. found
            .Select(hazard => new NearbyHazard(
                hazard.Id,
                hazard.Category,
                hazard.Severity,
                HazardMapService.StageOf(hazard.Status),
                hazard.RoadName,
                (int)Math.Round(1000 * RouteLine.Distance(
                    latitude, longitude, hazard.Latitude, hazard.Longitude)),
                hazard.ReportCount,
                hazard.CreatedAt,
                hazard.OwnReportId))
            .Where(hazard => hazard.DistanceMetres <= SameHazardKm * 1000)
            .OrderBy(hazard => hazard.DistanceMetres)
            .Take(MaxMatches)];
    }

    public async Task<ConfirmStatus> ConfirmAsync(
        Guid hazardId,
        bool stillThere,
        string userId,
        CancellationToken cancellationToken)
    {
        var status = await db.Hazards
            .Where(hazard => hazard.Id == hazardId && hazard.Status != HazardStatus.Rejected)
            .Select(hazard => (HazardStatus?)hazard.Status)
            .SingleOrDefaultAsync(cancellationToken);

        if (status is null)
        {
            return ConfirmStatus.NotFound;
        }

        if (!HazardMapService.Open.Contains(status.Value))
        {
            return ConfirmStatus.Closed;
        }

        if (await ChangeAnswerAsync())
        {
            return ConfirmStatus.Saved;
        }

        db.HazardConfirmations.Add(new HazardConfirmation
        {
            HazardId = hazardId,
            UserId = userId,
            StillThere = stillThere,
            AnsweredAt = clock.GetUtcNow()
        });
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException)
        {
            // Pressed twice: the other request was first, so only change its answer.
            db.ChangeTracker.Clear();
            if (!await ChangeAnswerAsync())
            {
                throw;
            }
        }

        return ConfirmStatus.Saved;

        async Task<bool> ChangeAnswerAsync()
        {
            var now = clock.GetUtcNow();
            return await db.HazardConfirmations
                .Where(answer => answer.HazardId == hazardId && answer.UserId == userId)
                .ExecuteUpdateAsync(
                    set => set
                        .SetProperty(answer => answer.StillThere, stillThere)
                        .SetProperty(answer => answer.AnsweredAt, now),
                    cancellationToken) == 1;
        }
    }

    public async Task<ConfirmationResponse> CountAsync(
        Guid hazardId,
        CancellationToken cancellationToken)
    {
        var answers = await db.HazardConfirmations
            .Where(answer => answer.HazardId == hazardId)
            .GroupBy(answer => answer.StillThere)
            .Select(group => new { StillThere = group.Key, Count = group.Count() })
            .ToListAsync(cancellationToken);

        var stillThere = answers.SingleOrDefault(group => group.StillThere)?.Count ?? 0;
        var gone = answers.SingleOrDefault(group => !group.StillThere)?.Count ?? 0;
        return new ConfirmationResponse(stillThere, gone, MayBeFixed(stillThere, gone));
    }

    public static bool MayBeFixed(int stillThere, int gone) =>
        gone >= HazardConfirmation.EnoughToDoubt && gone > stillThere;
}
