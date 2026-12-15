using System.ComponentModel.DataAnnotations;

namespace fove_backend.DTOs.Auth;

public class RegisterRequest
{
    // The pattern rejects names that are only spaces around one character.
    [Required(ErrorMessage = "Enter your full name.")]
    [StringLength(150, MinimumLength = 2)]
    [RegularExpression(@"^\s*\S.*\S\s*$", ErrorMessage = "Enter your full name.")]
    public string FullName { get; set; } = string.Empty;

    [Required(ErrorMessage = "Enter your email address.")]
    [EmailAddress(ErrorMessage = "Enter a valid email address.")]
    [StringLength(256)]
    public string Email { get; set; } = string.Empty;

    // Character rules are enforced by ASP.NET Core Identity (see Program.cs).
    [Required(ErrorMessage = "Create a password.")]
    [StringLength(128, MinimumLength = 8,
        ErrorMessage = "Use between 8 and 128 characters.")]
    public string Password { get; set; } = string.Empty;

    [Required(ErrorMessage = "Confirm your password.")]
    [Compare(nameof(Password), ErrorMessage = "Passwords do not match.")]
    public string ConfirmPassword { get; set; } = string.Empty;

    [Range(typeof(bool), "true", "true",
        ErrorMessage = "You need to accept the terms to continue.")]
    public bool AcceptTerms { get; set; }
}
