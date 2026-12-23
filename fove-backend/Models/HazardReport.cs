namespace fove_backend.Models;

/// <summary>
/// What one person reported about a hazard. These details stay as submitted,
/// even when staff correct the hazard itself.
/// </summary>
public class HazardReport
{
    public Guid Id { get; set; }

    public Guid HazardId { get; set; }

    public Hazard Hazard { get; set; } = null!;

    /// <summary>Null once the person has deleted their account.</summary>
    public string? ReporterId { get; set; }

    public string Title { get; set; } = string.Empty;

    public string Description { get; set; } = string.Empty;

    public HazardSeverity Severity { get; set; }

    public double Latitude { get; set; }

    public double Longitude { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    /// <summary>Set when the report waited on the phone for a network.</summary>
    public DateTimeOffset? SeenAt { get; set; }

    /// <summary>Chosen by the phone, so that sending the same report twice saves it once.</summary>
    public Guid? ClientId { get; set; }

    public List<ReportPhoto> Photos { get; set; } = [];
}
