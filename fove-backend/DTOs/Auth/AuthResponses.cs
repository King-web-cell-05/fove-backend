namespace fove_backend.DTOs.Auth;

/// <param name="OwnerToken">The browser sends this back together with the emailed code.</param>
public record RegisterResponse(
    string Email,
    bool EmailSent,
    int RetryAfterSeconds,
    string OwnerToken);

public record ResendVerificationResponse(int RetryAfterSeconds);

public record MessageResponse(string Message);

public record CurrentUserResponse(
    string FullName,
    string Email,
    IReadOnlyList<string> Roles);
