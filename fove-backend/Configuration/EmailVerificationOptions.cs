using System.ComponentModel.DataAnnotations;

namespace fove_backend.Configuration;

public class EmailVerificationOptions
{
    public const string SectionName = "EmailVerification";

    // Secret used to hash codes. Comes from User Secrets, never appsettings.json.
    [Required]
    [MinLength(32)]
    public string HashKey { get; set; } = string.Empty;

    public TimeSpan CodeLifetime { get; set; } = TimeSpan.FromMinutes(5);

    public TimeSpan ResendCooldown { get; set; } = TimeSpan.FromSeconds(60);

    [Range(1, 20)]
    public int MaxAttemptsPerCode { get; set; } = 5;

    [Range(1, 50)]
    public int MaxCodesPerHour { get; set; } = 5;

    /// <summary>
    /// For one internet address. Mobile networks put many people behind the same one,
    /// so this must not be too low.
    /// </summary>
    [Range(1, 1000)]
    public int MaxCodesPerVisitorPerHour { get; set; } = 20;

    /// <summary>
    /// For everyone together, in 24 hours. Keep it below what the Brevo plan allows,
    /// because other emails need room too.
    /// </summary>
    [Range(1, 1_000_000)]
    public int MaxCodesPerDay { get; set; } = 250;

    /// <summary>The part of the daily total that sign-ups cannot use.</summary>
    [Range(0, 1_000_000)]
    public int CodesKeptForResets { get; set; } = 50;
}
