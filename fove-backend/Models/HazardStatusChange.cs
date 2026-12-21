namespace fove_backend.Models;

public class HazardStatusChange
{
    public Guid Id { get; set; }

    public Guid HazardId { get; set; }

    public HazardStatus Status { get; set; }

    /// <summary>Null once the person has deleted their account.</summary>
    public string? ChangedById { get; set; }

    public DateTimeOffset ChangedAt { get; set; }
}
