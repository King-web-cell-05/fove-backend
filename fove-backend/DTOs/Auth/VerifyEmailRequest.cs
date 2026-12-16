
using System.ComponentModel.DataAnnotations;

namespace fove_backend.DTOs.Auth;

public class VerifyEmailRequest
{
    [Required]
    [EmailAddress]
    [StringLength(256)]
    public string Email { get; set; } = string.Empty;

    [Required]
    [StringLength(6, MinimumLength = 6)]
    [RegularExpression(@"^\d{6}$",
        ErrorMessage = "Verification code must contain exactly 6 digits.")]
    public string Code { get; set; } = string.Empty;

    /// <summary>From registering, or from signing in before the email is verified.</summary>
    [StringLength(64)]
    public string OwnerToken { get; set; } = string.Empty;
}
