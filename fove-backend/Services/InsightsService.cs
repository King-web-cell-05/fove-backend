using fove_backend.Data;
using fove_backend.DTOs.Admin;
using fove_backend.DTOs.Hazards;
using fove_backend.Models;
using fove_backend.Services.Places;
using Microsoft.EntityFrameworkCore;

namespace fove_backend.Services;

/// <summary>
/// Adds up what the reports say about roads. Only AdminInsightsController may use this.
/// Hazards that nobody has checked are always counted apart from verified ones.
/// </summary>
public class InsightsService(AppDbContext db, TimeProvider clock)
{
    private const int MaxRoads = 10;

    /// <summary>The place service is free and shared, so states are filled in bit by bit.</summary>
    private const int StatesAtOnce = 40;

    public async Task<InsightsResponse> GetAsync(
        InsightsQuery query,
        CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow();
        var hazards = db.Hazards.AsQueryable();
        if (query.Days is { } days)
        {
            var since = now.AddDays(-days);
            hazards = hazards.Where(hazard => hazard.CreatedAt >= since);
        }

        var rows = await hazards
            .Select(hazard => new
            {
                hazard.Id,
                hazard.Status,
                hazard.Severity,
                hazard.RoadName,
                hazard.State,
                VerifiedAt = hazard.StatusChanges
                    .Where(change => change.Status == HazardStatus.Verified)
                    .OrderBy(change => change.ChangedAt)
                    .Select(change => (DateTimeOffset?)change.ChangedAt)
                    .FirstOrDefault(),
                ResolvedAt = hazard.StatusChanges
                    .Where(change => change.Status == HazardStatus.Resolved)
                    .OrderByDescending(change => change.ChangedAt)
                    .Select(change => (DateTimeOffset?)change.ChangedAt)
                    .FirstOrDefault()
            })
            .ToListAsync(cancellationToken);

        // A rejected report was not a hazard, so it says nothing about a road.
        var real = rows.Where(row => row.Status != HazardStatus.Rejected).ToList();
        var known = real.ToLookup(row => HazardMapService.StageOf(row.Status));

        var roads = real
            .Where(row => row.RoadName is not null
                && HazardMapService.StageOf(row.Status) != HazardStage.Resolved)
            // The same name in two states is two roads
            .GroupBy(row => (Name: row.RoadName!.ToUpperInvariant(), row.State))
            .Select(road =>
            {
                var open = road
                    .Where(row => HazardMapService.StageOf(row.Status) == HazardStage.Verified)
                    .ToList();
                return new RoadInsight(
                    road.First().RoadName!,
                    road.Key.State,
                    open.Count,
                    open.Count(row => row.Severity >= HazardSeverity.High),
                    road.Count() - open.Count,
                    open.Sum(row => (int)row.Severity + 1));
            })
            .Where(road => road.VerifiedOpen > 0)
            .OrderByDescending(road => road.Score)
            .ThenByDescending(road => road.NotVerified)
            .ThenBy(road => road.Name)
            .Take(MaxRoads);

        var states = real
            .Where(row => row.State is not null)
            .GroupBy(row => row.State!)
            .Select(state => new StateInsight(
                state.Key,
                state.Count(row => HazardMapService.StageOf(row.Status) == HazardStage.Reported),
                state.Count(row => HazardMapService.StageOf(row.Status) == HazardStage.Verified),
                state.Count(row => row.Status == HazardStatus.Resolved)))
            .OrderByDescending(state => state.VerifiedOpen)
            .ThenByDescending(state => state.NotVerified + state.Resolved)
            .ThenBy(state => state.State);

        var repaired = known[HazardStage.Resolved]
            .Where(row => row.VerifiedAt is not null && row.ResolvedAt >= row.VerifiedAt)
            .Select(row => (row.ResolvedAt!.Value - row.VerifiedAt!.Value).TotalDays)
            .ToList();
        var waiting = known[HazardStage.Verified]
            .Where(row => row.VerifiedAt is not null)
            .Select(row => (now - row.VerifiedAt!.Value).TotalDays)
            .ToList();

        return new InsightsResponse(
            new InsightTotals(
                known[HazardStage.Reported].Count(),
                known[HazardStage.Verified].Count(),
                known[HazardStage.Resolved].Count(),
                rows.Count - real.Count),
            [.. roads],
            [.. states],
            real.Count(row => row.State is null),
            new RepairInsight(repaired.Count, Median(repaired), waiting.Count, Median(waiting)));
    }

    /// <summary>
    /// The state is normally filled in by itself. When the place service refuses our
    /// server, the admin's browser asks it instead.
    /// </summary>
    public async Task<IReadOnlyList<HazardWithoutState>> GetWithoutStateAsync(
        CancellationToken cancellationToken) =>
        await db.Hazards
            .Where(hazard => hazard.State == null && hazard.Status != HazardStatus.Rejected)
            .OrderByDescending(hazard => hazard.Id)
            .Take(StatesAtOnce)
            .Select(hazard => new HazardWithoutState(hazard.Id, hazard.Latitude, hazard.Longitude))
            .ToListAsync(cancellationToken);

    /// <summary>False when it is not a state. A state that is already known stays.</summary>
    public async Task<bool> SetStateAsync(
        HazardStateRequest request,
        CancellationToken cancellationToken)
    {
        if (NigerianStates.Find(request.State) is not { } state)
        {
            return false;
        }

        await db.Hazards
            .Where(hazard => hazard.Id == request.HazardId && hazard.State == null)
            .ExecuteUpdateAsync(
                set => set.SetProperty(hazard => hazard.State, state),
                cancellationToken);
        return true;
    }

    private static double? Median(List<double> values)
    {
        if (values.Count == 0)
        {
            return null;
        }

        values.Sort();
        var middle = values.Count / 2;
        var median = values.Count % 2 == 1
            ? values[middle]
            : (values[middle - 1] + values[middle]) / 2;
        return Math.Round(median, 1);
    }
}
