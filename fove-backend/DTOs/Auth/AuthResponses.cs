namespace fove_backend.DTOs.Auth;

public record RegisterResponse(string Email, bool EmailSent, int RetryAfterSeconds);

public record ResendVerificationResponse(int RetryAfterSeconds);

public record MessageResponse(string Message);

public record CurrentUserResponse(
    string FullName,
    string Email,
    IReadOnlyList<string> Roles);
