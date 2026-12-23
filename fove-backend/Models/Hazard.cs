namespace fove_backend.Models;

/// <summary>
/// One real problem on a road. Several people can report the same hazard.
/// </summary>
public class Hazard
{
    public Guid Id { get; set; }

    public int CategoryId { get; set; }

    public HazardCategory Category { get; set; } = null!;

    // Starts as the first reporter's choice. Staff can correct it on review.
    public HazardSeverity Severity { get; set; }

    public HazardStatus Status { get; set; } = HazardStatus.Submitted;

    public string? RoadName { get; set; }

    /// <summary>The Nigerian state, filled in shortly after the report. Null when unknown.</summary>
    public string? State { get; set; }

    /// <summary>When people with this hazard on their saved route were told. Only once.</summary>
    public DateTimeOffset? AlertedAt { get; set; }

    public double Latitude { get; set; }

    public double Longitude { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    public List<HazardReport> Reports { get; set; } = [];

    public List<HazardStatusChange> StatusChanges { get; set; } = [];

    public List<HazardConfirmation> Confirmations { get; set; } = [];
}
