using fove_backend.Data;
using fove_backend.DTOs.Saved;
using fove_backend.Models;
using fove_backend.Services.Trips;
using Microsoft.EntityFrameworkCore;

namespace fove_backend.Services;

public enum SaveStatus
{
    Saved,
    TooMany,
    NoRoute,
    Unavailable
}

/// <summary>Someone's own places and trips. Every method only touches those of that person.</summary>
public class SavedService(AppDbContext db, RouteService routes, TimeProvider clock)
{
    public const int MaxPlaces = 12;
    public const int MaxTrips = 8;

    public async Task<IReadOnlyList<SavedPlaceResponse>> GetPlacesAsync(
        string userId,
        CancellationToken cancellationToken) =>
        await db.SavedPlaces
            .Where(place => place.UserId == userId)
            .OrderBy(place => place.CreatedAt)
            .Select(place => new SavedPlaceResponse(
                place.Id,
                place.Label,
                place.PlaceName,
                place.Latitude,
                place.Longitude))
            .ToListAsync(cancellationToken);

    /// <summary>A label that is already used gets the new place.</summary>
    public async Task<SaveStatus> SavePlaceAsync(
        SavePlaceRequest request,
        string userId,
        CancellationToken cancellationToken)
    {
        var label = Clean(request.Label);
        var place = await db.SavedPlaces.SingleOrDefaultAsync(
            place => place.UserId == userId && place.Label == label,
            cancellationToken);
        if (place is null)
        {
            if (await db.SavedPlaces.CountAsync(
                    other => other.UserId == userId,
                    cancellationToken) >= MaxPlaces)
            {
                return SaveStatus.TooMany;
            }

            var now = clock.GetUtcNow();
            place = new SavedPlace
            {
                Id = Guid.CreateVersion7(now),
                UserId = userId,
                Label = label,
                CreatedAt = now
            };
            db.SavedPlaces.Add(place);
        }

        place.PlaceName = Clean(request.PlaceName);
        place.Latitude = request.Latitude!.Value;
        place.Longitude = request.Longitude!.Value;
        await db.SaveChangesAsync(cancellationToken);
        return SaveStatus.Saved;
    }

    public async Task<bool> DeletePlaceAsync(
        Guid id,
        string userId,
        CancellationToken cancellationToken) =>
        await db.SavedPlaces
            .Where(place => place.Id == id && place.UserId == userId)
            .ExecuteDeleteAsync(cancellationToken) == 1;

    public async Task<IReadOnlyList<SavedTripResponse>> GetTripsAsync(
        string userId,
        CancellationToken cancellationToken) =>
        await db.SavedTrips
            .Where(trip => trip.UserId == userId)
            .OrderBy(trip => trip.CreatedAt)
            .Select(trip => new SavedTripResponse(
                trip.Id,
                trip.Name,
                new SavedPoint(trip.FromName, trip.FromLatitude, trip.FromLongitude),
                new SavedPoint(trip.ToName, trip.ToLatitude, trip.ToLongitude),
                trip.Mode,
                trip.Alerts))
            .ToListAsync(cancellationToken);

    /// <summary>A name that is already used gets the new trip.</summary>
    public async Task<SaveStatus> SaveTripAsync(
        SaveTripRequest request,
        string userId,
        CancellationToken cancellationToken)
    {
        var name = Clean(request.Name);
        var trip = await db.SavedTrips.SingleOrDefaultAsync(
            trip => trip.UserId == userId && trip.Name == name,
            cancellationToken);
        if (trip is null
            && await db.SavedTrips.CountAsync(
                other => other.UserId == userId,
                cancellationToken) >= MaxTrips)
        {
            return SaveStatus.TooMany;
        }

        var (status, found) = await routes.FindAsync(
            request.From!,
            request.To!,
            request.Mode!.Value,
            cancellationToken);
        // Alerts must watch the road the person chose
        var route = found.FirstOrDefault(item => item.Id == request.RouteId) ?? found.FirstOrDefault();
        if (route is null)
        {
            return status == RouteStatus.NotPossible ? SaveStatus.NoRoute : SaveStatus.Unavailable;
        }

        if (trip is null)
        {
            var now = clock.GetUtcNow();
            trip = new SavedTrip
            {
                Id = Guid.CreateVersion7(now),
                UserId = userId,
                Name = name,
                CreatedAt = now
            };
            db.SavedTrips.Add(trip);
        }

        trip.FromName = Clean(request.From!.Name);
        trip.FromLatitude = request.From.Latitude!.Value;
        trip.FromLongitude = request.From.Longitude!.Value;
        trip.ToName = Clean(request.To!.Name);
        trip.ToLatitude = request.To.Latitude!.Value;
        trip.ToLongitude = request.To.Longitude!.Value;
        trip.Mode = request.Mode.Value;
        trip.Alerts = request.Alerts;
        trip.Shape = route.Shape;
        (trip.South, trip.West, trip.North, trip.East) = new RouteLine(route.Shape).Bounds;
        await db.SaveChangesAsync(cancellationToken);
        return SaveStatus.Saved;
    }

    public async Task<bool> SetAlertsAsync(
        Guid id,
        bool alerts,
        string userId,
        CancellationToken cancellationToken) =>
        await db.SavedTrips
            .Where(trip => trip.Id == id && trip.UserId == userId)
            .ExecuteUpdateAsync(
                set => set.SetProperty(trip => trip.Alerts, alerts),
                cancellationToken) == 1;

    public async Task<bool> DeleteTripAsync(
        Guid id,
        string userId,
        CancellationToken cancellationToken) =>
        await db.SavedTrips
            .Where(trip => trip.Id == id && trip.UserId == userId)
            .ExecuteDeleteAsync(cancellationToken) == 1;

    // PostgreSQL text cannot contain the null character.
    private static string Clean(string value) => value.Replace("\0", "").Trim();
}
