using fove_backend.DTOs.Auth;
using fove_backend.Models;
using Microsoft.AspNetCore.Identity;

namespace fove_backend.Services;

public enum LoginStatus
{
    SignedIn,
    InvalidCredentials,
    LockedOut,
    EmailNotVerified,
    Suspended
}

public record LoginResult(LoginStatus Status, ApplicationUser? User = null);

public class LoginService(
    UserManager<ApplicationUser> userManager,
    SignInManager<ApplicationUser> signInManager,
    ILogger<LoginService> logger)
{
    public async Task<LoginResult> LoginAsync(LoginRequest request)
    {
        var user = await userManager.FindByEmailAsync(request.Email.Trim());
        if (user is null)
        {
            // Do the same slow hashing work as for a real account, so response
            // times do not reveal which emails are registered.
            userManager.PasswordHasher.HashPassword(new ApplicationUser(), request.Password);
            return new LoginResult(LoginStatus.InvalidCredentials);
        }

        var check = await signInManager.CheckPasswordSignInAsync(
            user,
            request.Password,
            lockoutOnFailure: true);

        if (check.IsLockedOut)
        {
            logger.LogWarning("Sign-in is locked for user {UserId}.", user.Id);
            return new LoginResult(LoginStatus.LockedOut);
        }

        if (!check.Succeeded)
        {
            return new LoginResult(LoginStatus.InvalidCredentials);
        }

        // Account status is only revealed to someone who knows the password.
        if (user.IsSuspended)
        {
            return new LoginResult(LoginStatus.Suspended);
        }

        if (!user.EmailConfirmed)
        {
            return new LoginResult(LoginStatus.EmailNotVerified, user);
        }

        await signInManager.SignInAsync(user, isPersistent: request.RememberMe);
        return new LoginResult(LoginStatus.SignedIn, user);
    }
}
