using System.ComponentModel.DataAnnotations;

namespace fove_backend.DTOs.Auth;

public class ForgotPasswordRequest
{
    [Required(ErrorMessage = "Enter your email address.")]
    [EmailAddress(ErrorMessage = "Enter a valid email address.")]
    [StringLength(256)]
    public string Email { get; set; } = string.Empty;
}

public class ResetPasswordRequest
{
    [Required(ErrorMessage = "Enter your email address.")]
    [EmailAddress(ErrorMessage = "Enter a valid email address.")]
    [StringLength(256)]
    public string Email { get; set; } = string.Empty;

    [Required(ErrorMessage = "Enter the 8-digit code.")]
    [RegularExpression("^[0-9]{8}$", ErrorMessage = "Enter the 8-digit code.")]
    public string Code { get; set; } = string.Empty;

    // Character rules are enforced by ASP.NET Core Identity (see Program.cs).
    [Required(ErrorMessage = "Create a password.")]
    [StringLength(128, MinimumLength = 8,
        ErrorMessage = "Use between 8 and 128 characters.")]
    public string Password { get; set; } = string.Empty;

    [Required(ErrorMessage = "Confirm your password.")]
    [Compare(nameof(Password), ErrorMessage = "Passwords do not match.")]
    public string ConfirmPassword { get; set; } = string.Empty;
}
