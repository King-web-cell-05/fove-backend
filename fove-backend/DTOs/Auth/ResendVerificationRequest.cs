using System.ComponentModel.DataAnnotations;

namespace fove_backend.DTOs.Auth;

public class ResendVerificationRequest
{
    [Required]
    [EmailAddress]
    [StringLength(256)]
    public string Email { get; set; } = string.Empty;
}
