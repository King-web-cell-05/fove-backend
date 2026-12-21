using fove_backend.Models;
using fove_backend.Services.Email;
using Microsoft.AspNetCore.Identity;

namespace fove_backend.Services;

public enum DeleteAccountStatus
{
    Deleted,
    WrongPassword,
    LockedOut,
    IsAdmin,
    Suspended,
    ChangedMeanwhile
}

/// <summary>
/// Deletes a person's own account for good. The database removes their codes, roles
/// and "Still there?" answers with it. Their reports stay, but no longer point to anyone.
/// </summary>
public class AccountDeletionService(
    UserManager<ApplicationUser> users,
    SignInManager<ApplicationUser> signIn,
    IEmailQueue emails,
    ILogger<AccountDeletionService> logger)
{
    public async Task<DeleteAccountStatus> DeleteAsync(ApplicationUser user, string password)
    {
        // Wrong passwords count towards the same lock as at sign-in.
        var check = await signIn.CheckPasswordSignInAsync(user, password, lockoutOnFailure: true);
        if (check.IsLockedOut)
        {
            return DeleteAccountStatus.LockedOut;
        }

        if (!check.Succeeded)
        {
            return DeleteAccountStatus.WrongPassword;
        }

        // Otherwise a suspended person could delete the account and register again.
        if (user.IsSuspended)
        {
            return DeleteAccountStatus.Suspended;
        }

        // The app must not lose its last admin by a tap on a phone.
        if (await users.IsInRoleAsync(user, AppRoles.Admin))
        {
            return DeleteAccountStatus.IsAdmin;
        }

        var goodbye = AccountEmails.Deleted(user.Email!, user.FullName);
        var result = await users.DeleteAsync(user);
        if (!result.Succeeded)
        {
            return DeleteAccountStatus.ChangedMeanwhile;
        }

        logger.LogInformation("User {UserId} deleted their account.", user.Id);
        emails.Add(goodbye);
        return DeleteAccountStatus.Deleted;
    }
}
