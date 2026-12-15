using fove_backend.Models;
using Microsoft.AspNetCore.Identity;

namespace fove_backend.Services;

public enum SuspensionStatus
{
    Saved,
    NotFound,
    IsAdmin,
    ChangedBySomeoneElse
}

/// <summary>Suspends and restores accounts. Only AdminUsersController may use this.</summary>
public class UserSuspensionService(
    UserManager<ApplicationUser> users,
    ILogger<UserSuspensionService> logger)
{
    public async Task<SuspensionStatus> SetAsync(string id, bool suspended, string adminId)
    {
        var user = await users.FindByIdAsync(id);
        if (user is null)
        {
            return SuspensionStatus.NotFound;
        }

        // Keeps admins from locking out each other or themselves. The role can
        // only be taken away on the server, with the remove-admin command.
        if (suspended && await users.IsInRoleAsync(user, AppRoles.Admin))
        {
            return SuspensionStatus.IsAdmin;
        }

        if (user.IsSuspended == suspended)
        {
            return SuspensionStatus.Saved;
        }

        // Saves both at once. The new stamp ends existing sessions, also when
        // the account is restored again soon after.
        user.IsSuspended = suspended;
        var result = await users.UpdateSecurityStampAsync(user);
        if (!result.Succeeded)
        {
            return SuspensionStatus.ChangedBySomeoneElse;
        }

        logger.LogInformation(
            "Admin {AdminId} set suspended to {Suspended} for user {UserId}.",
            adminId,
            suspended,
            id);
        return SuspensionStatus.Saved;
    }
}
