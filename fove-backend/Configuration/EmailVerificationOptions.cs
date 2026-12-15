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
}
