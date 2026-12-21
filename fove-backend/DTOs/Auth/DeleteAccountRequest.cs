using System.ComponentModel.DataAnnotations;

namespace fove_backend.DTOs.Auth;

public class DeleteAccountRequest
{
    [Required(ErrorMessage = "Enter your password.")]
    [StringLength(128, ErrorMessage = "That password is not correct.")]
    public string Password { get; set; } = string.Empty;
}
