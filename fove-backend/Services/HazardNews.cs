using System.Threading.Channels;
using fove_backend.Data;
using fove_backend.Models;
using fove_backend.Services.Places;
using fove_backend.Services.Push;
using fove_backend.Services.Trips;
using Microsoft.EntityFrameworkCore;

namespace fove_backend.Services;

public record HazardNews(Guid HazardId);

public interface IHazardNewsQueue
{
    /// <summary>Returns at once. The work happens in the background.</summary>
    void Add(HazardNews news);
}

/// <summary>
/// Looks at new and newly verified hazards one after the other. Waiting news is kept in
/// memory only, so a restart loses it. The hazard itself is always saved before.
/// </summary>
public class HazardNewsQueue(IServiceScopeFactory scopes, ILogger<HazardNewsQueue> logger)
    : BackgroundService, IHazardNewsQueue
{
    private readonly Channel<HazardNews> _waiting = Channel.CreateUnbounded<HazardNews>();

    public void Add(HazardNews news) => _waiting.Writer.TryWrite(news);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await foreach (var news in _waiting.Reader.ReadAllAsync(stoppingToken))
        {
            try
            {
                using var scope = scopes.CreateScope();
                await scope.ServiceProvider.GetRequiredService<HazardNewsService>()
                    .HandleAsync(news, stoppingToken);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                logger.LogError(exception, "News about hazard {HazardId} failed.", news.HazardId);
            }
        }
    }
}

public class HazardNewsService(
    AppDbContext db,
    PlaceSearchService places,
    ReporterTrustService trust,
    PushDeviceService devices,
    TimeProvider clock,
    ILogger<HazardNewsService> logger)
{
    /// <summary>The same distance that the trip planner uses for "on the way".</summary>
    private const double BesideKm = TripService.BesideKm;
    private const double Margin = 0.001;
    private static readonly TimeSpan RetryPause = TimeSpan.FromSeconds(3);

    public async Task HandleAsync(HazardNews news, CancellationToken cancellationToken)
    {
        var hazard = await db.Hazards.AsNoTracking()
            .Include(hazard => hazard.Category)
            .Include(hazard => hazard.Reports)
            .SingleOrDefaultAsync(hazard => hazard.Id == news.HazardId, cancellationToken);
        if (hazard is null)
        {
            return;
        }

        await TellAsync(hazard, cancellationToken);

        if (hazard.State is null
            && await places.StateAsync(hazard.Latitude, hazard.Longitude, cancellationToken)
                is { } state)
        {
            await db.Hazards
                .Where(other => other.Id == hazard.Id)
                .ExecuteUpdateAsync(
                    set => set.SetProperty(other => other.State, state),
                    cancellationToken);
        }
    }

    private async Task TellAsync(Hazard hazard, CancellationToken cancellationToken)
    {
        if (hazard.AlertedAt is not null
            || hazard.Severity == HazardSeverity.Low
            || !HazardMapService.Open.Contains(hazard.Status))
        {
            return;
        }

        // One stranger must not be able to alarm everyone on a road.
        var reporters = hazard.Reports.Select(report => report.ReporterId).OfType<string>().ToList();
        var verified = HazardMapService.StageOf(hazard.Status) == DTOs.Hazards.HazardStage.Verified;
        if (!verified
            && reporters.Count < 2
            && !(await trust.FindTrustedAsync(cancellationToken)).Any(reporters.Contains))
        {
            return;
        }

        // Only the first one to write this sends the alerts.
        var now = clock.GetUtcNow();
        if (await db.Hazards
                .Where(other => other.Id == hazard.Id && other.AlertedAt == null)
                .ExecuteUpdateAsync(
                    set => set.SetProperty(other => other.AlertedAt, now),
                    cancellationToken) == 0)
        {
            return;
        }

        var near = await db.SavedTrips
            .Where(trip => trip.Alerts
                && !reporters.Contains(trip.UserId)
                && trip.South - Margin <= hazard.Latitude && trip.North + Margin >= hazard.Latitude
                && trip.West - Margin <= hazard.Longitude && trip.East + Margin >= hazard.Longitude
                && db.Users.Any(user => user.Id == trip.UserId && !user.IsSuspended)
                && db.PushDevices.Any(device => device.UserId == trip.UserId))
            .OrderBy(trip => trip.CreatedAt)
            .Select(trip => new { trip.UserId, trip.Name, trip.Shape })
            .ToListAsync(cancellationToken);

        // One alert for each person, even if the hazard is on several of their routes
        var routes = near
            .Where(trip => new RouteLine(trip.Shape)
                .Nearest(hazard.Latitude, hazard.Longitude).AwayKm <= BesideKm)
            .DistinctBy(trip => trip.UserId)
            .ToDictionary(trip => trip.UserId, trip => trip.Name);
        if (routes.Count == 0)
        {
            return;
        }

        var userIds = routes.Keys.ToList();
        var sent = 0;
        async Task<List<PushDevice>> SendAsync(List<PushDevice> to)
        {
            var failed = new List<PushDevice>();
            foreach (var device in to)
            {
                var result = await devices.SendAsync(
                    device,
                    Message(hazard, routes[device.UserId], verified),
                    cancellationToken);
                if (result == PushResult.Sent)
                {
                    sent++;
                }
                else if (result == PushResult.Failed)
                {
                    failed.Add(device);
                }
            }

            return failed;
        }

        var failed = await SendAsync(await db.PushDevices.AsNoTracking()
            .Where(device => userIds.Contains(device.UserId))
            .ToListAsync(cancellationToken));
        if (failed.Count > 0)
        {
            // This hazard is never announced again, so a short outage gets a second chance.
            await Task.Delay(RetryPause, cancellationToken);
            await SendAsync(failed);
        }

        logger.LogInformation("Hazard {HazardId}: {Count} alerts sent.", hazard.Id, sent);
    }

    private static PushMessage Message(Hazard hazard, string route, bool verified)
    {
        // The road name is typed by the reporter, so it waits until an admin has seen it.
        var where = verified && hazard.RoadName is { } road ? $" on {road}" : "";
        return new PushMessage(
            $"{hazard.Category.Name} on your route",
            $"{route}: {hazard.Severity.ToString().ToLowerInvariant()} severity{where}. "
                + (verified ? "Verified by FOVE." : "Reported, not verified yet."),
            FormattableString.Invariant($"/map#{hazard.Latitude:F6},{hazard.Longitude:F6}"),
            hazard.Id.ToString("N"));
    }
}
