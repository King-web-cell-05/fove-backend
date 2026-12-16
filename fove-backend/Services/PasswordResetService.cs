using fove_backend.Data;
using fove_backend.DTOs.Auth;
using fove_backend.Models;
using fove_backend.Services.Email;
using Microsoft.AspNetCore.Identity;

namespace fove_backend.Services;

public enum ResetPasswordStatus
{
    Changed,
    InvalidCode,
    WeakPassword
}

public record ResetPasswordResult(
    ResetPasswordStatus Status,
    IReadOnlyList<IdentityError>? Errors = null);

public class PasswordResetService(
    AppDbContext db,
    UserManager<ApplicationUser> userManager,
    EmailVerificationService codes,
    IEmailService emailService,
    ILogger<PasswordResetService> logger)
{
    /// <summary>Null means that no code is sent: there is no account that may reset.</summary>
    public async Task<SendCodeResult?> SendCodeAsync(
        string email,
        CancellationToken cancellationToken)
    {
        var user = await FindAsync(email);
        return user is null
            ? null
            : await codes.SendCodeAsync(user, CodePurpose.ResetPassword, cancellationToken);
    }

    /// <summary>
    /// Every problem with the email or code gives the same answer, so callers
    /// cannot tell an unknown email from a wrong or expired code.
    /// </summary>
    public async Task<ResetPasswordResult> ResetAsync(
        ResetPasswordRequest request,
        CancellationToken cancellationToken)
    {
        var user = await FindAsync(request.Email);

        // Checked first, so a weak password does not use up the code.
        var errors = new List<IdentityError>();
        foreach (var validator in userManager.PasswordValidators)
        {
            var check = await validator.ValidateAsync(
                userManager,
                user ?? new ApplicationUser(),
                request.Password);
            errors.AddRange(check.Errors);
        }

        if (errors.Count > 0)
        {
            return new ResetPasswordResult(ResetPasswordStatus.WeakPassword, errors);
        }

        var code = user is null
            ? null
            : await codes.CheckAsync(
                user,
                request.Code,
                CodePurpose.ResetPassword,
                cancellationToken);
        if (user is null || code is null)
        {
            return new ResetPasswordResult(ResetPasswordStatus.InvalidCode);
        }

        // The code is used and the password changed together, or neither.
        await using (var transaction =
            await db.Database.BeginTransactionAsync(cancellationToken))
        {
            if (!await codes.UseAsync(code, cancellationToken))
            {
                return new ResetPasswordResult(ResetPasswordStatus.InvalidCode);
            }

            // Opens an account that was locked by wrong passwords. The person
            // just proved that the inbox is theirs.
            user.LockoutEnd = null;
            user.AccessFailedCount = 0;

            // Also changes the security stamp, which ends all existing sessions.
            var changed = await userManager.ResetPasswordAsync(
                user,
                await userManager.GeneratePasswordResetTokenAsync(user),
                request.Password);
            if (!changed.Succeeded)
            {
                logger.LogWarning("Could not reset the password of user {UserId}.", user.Id);
                return new ResetPasswordResult(ResetPasswordStatus.InvalidCode);
            }

            await transaction.CommitAsync(cancellationToken);
        }

        logger.LogInformation("User {UserId} reset their password.", user.Id);

        // The password is already changed, so a failed email must not undo that.
        if (!await emailService.SendAsync(
                PasswordEmails.Changed(user.Email!, user.FullName),
                cancellationToken))
        {
            logger.LogWarning("The password notice for user {UserId} was not sent.", user.Id);
        }

        return new ResetPasswordResult(ResetPasswordStatus.Changed);
    }

    private async Task<ApplicationUser?> FindAsync(string email)
    {
        var user = await userManager.FindByEmailAsync(email.Trim());
        return user is { EmailConfirmed: true, IsSuspended: false } ? user : null;
    }
}
