namespace fove_backend.Models;

/// <summary>A browser or phone where someone switched on alerts.</summary>
public class PushDevice
{
    public Guid Id { get; set; }

    public string UserId { get; set; } = string.Empty;

    /// <summary>The address at Google, Apple, Mozilla or Microsoft that reaches this device.</summary>
    public string Endpoint { get; set; } = string.Empty;

    // Messages are encrypted with these, so only the device can read them.
    public string P256dh { get; set; } = string.Empty;

    public string Auth { get; set; } = string.Empty;

    public DateTimeOffset CreatedAt { get; set; }
}
