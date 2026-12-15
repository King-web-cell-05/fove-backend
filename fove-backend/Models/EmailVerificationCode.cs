
namespace fove_backend.Models;

public class EmailVerificationCode
{
    public Guid Id { get; set; } = Guid.NewGuid();

    public string UserId { get; set; } = string.Empty;

    // Store a keyed hash, never the actual verification code.
    public string CodeHash { get; set; } = string.Empty;

    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;

    public DateTimeOffset ExpiresAt { get; set; }

    public DateTimeOffset? ConsumedAt { get; set; }

    public DateTimeOffset? LastSentAt { get; set; }

    public int FailedAttempts { get; set; }

    public bool IsConsumed => ConsumedAt.HasValue;
}
