using fove_backend.DTOs.Trips;

namespace fove_backend.Models;

/// <summary>A trip someone makes often. Only that person can see it.</summary>
public class SavedTrip
{
    public Guid Id { get; set; }

    public string UserId { get; set; } = string.Empty;

    public string Name { get; set; } = string.Empty;

    public string FromName { get; set; } = string.Empty;

    public double FromLatitude { get; set; }

    public double FromLongitude { get; set; }

    public string ToName { get; set; } = string.Empty;

    public double ToLatitude { get; set; }

    public double ToLongitude { get; set; }

    public TripMode Mode { get; set; }

    /// <summary>The person wants to hear about new hazards on this route.</summary>
    public bool Alerts { get; set; }

    /// <summary>The route when it was saved, so a new hazard can be compared with it.</summary>
    public string Shape { get; set; } = string.Empty;

    // The box around the route. The database can skip most trips with it.
    public double South { get; set; }

    public double West { get; set; }

    public double North { get; set; }

    public double East { get; set; }

    public DateTimeOffset CreatedAt { get; set; }
}
