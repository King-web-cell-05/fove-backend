namespace fove_backend.Models;

public class HazardStatusChange
{
    public Guid Id { get; set; }

    public Guid HazardId { get; set; }

    public HazardStatus Status { get; set; }

    public string ChangedById { get; set; } = string.Empty;

    public DateTimeOffset ChangedAt { get; set; }
}
