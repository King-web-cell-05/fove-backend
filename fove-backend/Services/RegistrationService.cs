using fove_backend.Data;
using fove_backend.DTOs.Auth;
using fove_backend.Models;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace fove_backend.Services;

public enum RegistrationStatus
{
    Registered,
    EmailTaken,
    TooSoon,
    Invalid
}

public record RegistrationResult(
    RegistrationStatus Status,
    bool EmailSent = false,
    int RetryAfterSeconds = 0,
    string OwnerToken = "",
    IReadOnlyList<IdentityError>? Errors = null);

public class RegistrationService(
    AppDbContext db,
    UserManager<ApplicationUser> userManager,
    EmailVerificationService verification,
    ILogger<RegistrationService> logger)
{
    public async Task<RegistrationResult> RegisterAsync(
        RegisterRequest request,
        CancellationToken cancellationToken)
    {
        var email = request.Email.Trim();
        var fullName = request.FullName.Trim();

        var user = await userManager.FindByEmailAsync(email);
        RegistrationResult? failure;

        if (user is null)
        {
            user = new ApplicationUser
            {
                UserName = email,
                Email = email,
                FullName = fullName
            };
            failure = await CreateAsync(user, request.Password, cancellationToken);
        }
        else if (user.EmailConfirmed || user.IsSuspended)
        {
            return new RegistrationResult(RegistrationStatus.EmailTaken);
        }
        else
        {
            failure = await RestartAsync(user, fullName, request.Password, cancellationToken);
        }

        if (failure is not null)
        {
            return failure;
        }

        var sendResult = await verification.SendCodeAsync(user, cancellationToken);

        return new RegistrationResult(
            RegistrationStatus.Registered,
            EmailSent: sendResult.Status == SendCodeStatus.Sent,
            RetryAfterSeconds: sendResult.RetryAfterSeconds,
            OwnerToken: verification.OwnerToken(user));
    }

    private async Task<RegistrationResult?> CreateAsync(
        ApplicationUser user,
        string password,
        CancellationToken cancellationToken)
    {
        // The account and its role are saved together or not at all.
        await using var transaction =
            await db.Database.BeginTransactionAsync(cancellationToken);

        try
        {
            var created = await userManager.CreateAsync(user, password);
            if (!created.Succeeded)
            {
                return FromErrors(created.Errors);
            }

            // The role is fixed here. It is never read from the request.
            var roleAdded = await userManager.AddToRoleAsync(user, AppRoles.User);
            if (!roleAdded.Succeeded)
            {
                throw new InvalidOperationException("The default role could not be assigned.");
            }

            await transaction.CommitAsync(cancellationToken);
            return null;
        }
        catch (DbUpdateException exception)
        {
            // Two requests for the same email: the unique index rejects the second.
            logger.LogWarning(exception, "A registration was rejected by the database.");
            return new RegistrationResult(RegistrationStatus.EmailTaken);
        }
    }

    // An unverified account belongs to nobody yet. The latest registration replaces
    // its password, so nobody can reserve someone else's email with a known password.
    private async Task<RegistrationResult?> RestartAsync(
        ApplicationUser user,
        string fullName,
        string password,
        CancellationToken cancellationToken)
    {
        var wait = await verification.GetSendWaitSecondsAsync(user.Id, cancellationToken);
        if (wait > 0)
        {
            return new RegistrationResult(
                RegistrationStatus.TooSoon,
                RetryAfterSeconds: wait);
        }

        var errors = new List<IdentityError>();
        foreach (var validator in userManager.PasswordValidators)
        {
            var valid = await validator.ValidateAsync(userManager, user, password);
            errors.AddRange(valid.Errors);
        }

        if (errors.Count > 0)
        {
            return FromErrors(errors);
        }

        user.FullName = fullName;
        user.PasswordHash = userManager.PasswordHasher.HashPassword(user, password);

        // Saves the changes above and signs out anything using the old password.
        var updated = await userManager.UpdateSecurityStampAsync(user);
        return updated.Succeeded ? null : FromErrors(updated.Errors);
    }

    private static RegistrationResult FromErrors(IEnumerable<IdentityError> errors)
    {
        var list = errors.ToList();
        var taken = list.Any(error => error.Code
            is nameof(IdentityErrorDescriber.DuplicateEmail)
            or nameof(IdentityErrorDescriber.DuplicateUserName));

        return taken
            ? new RegistrationResult(RegistrationStatus.EmailTaken)
            : new RegistrationResult(RegistrationStatus.Invalid, Errors: list);
    }
}
