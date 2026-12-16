namespace fove_backend.Models;

/// <summary>
/// One person's latest answer to "Is it still there?". It never changes the
/// status by itself: staff decide, with these answers as a hint.
/// </summary>
public class HazardConfirmation
{
    /// <summary>This many people must say it is fixed before we pass that on.</summary>
    public const int EnoughToDoubt = 3;

    public Guid HazardId { get; set; }

    public string UserId { get; set; } = string.Empty;

    public bool StillThere { get; set; }

    public DateTimeOffset AnsweredAt { get; set; }
}
