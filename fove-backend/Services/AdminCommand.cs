using fove_backend.Models;
using Microsoft.AspNetCore.Identity;

namespace fove_backend.Services;

/// <summary>
/// Gives or takes the Admin role from a terminal on the server. There is no web
/// address for this on purpose: whoever runs it already controls the server.
/// </summary>
public static class AdminCommand
{
    public const string Make = "make-admin";
    public const string Remove = "remove-admin";

    /// <summary>Returns the exit code: 0 when it worked.</summary>
    public static async Task<int> RunAsync(
        IServiceProvider services,
        string command,
        string email,
        TextWriter output)
    {
        using var scope = services.CreateScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();

        var user = await users.FindByEmailAsync(email.Trim());
        if (user is null)
        {
            return await Fail("No account uses this email. Register it on the website first.");
        }

        var isAdmin = await users.IsInRoleAsync(user, AppRoles.Admin);
        if (command == Remove)
        {
            if (!isAdmin)
            {
                return await Fail("This account is not an admin.");
            }

            Check(await users.RemoveFromRoleAsync(user, AppRoles.Admin));
            // Ends the sessions that still carry the role
            Check(await users.UpdateSecurityStampAsync(user));
            await output.WriteLineAsync("Done. This account is no longer an admin.");
            return 0;
        }

        if (!user.EmailConfirmed)
        {
            return await Fail("This email is not verified yet. Enter the code from the email first.");
        }

        if (user.IsSuspended)
        {
            return await Fail("This account is suspended.");
        }

        if (isAdmin)
        {
            await output.WriteLineAsync("This account is already an admin.");
            return 0;
        }

        Check(await users.AddToRoleAsync(user, AppRoles.Admin));
        await output.WriteLineAsync("Done. This account is now an admin. Sign out and in again to use it.");
        return 0;

        async Task<int> Fail(string reason)
        {
            await output.WriteLineAsync($"Nothing was changed. {reason}");
            return 1;
        }
    }

    private static void Check(IdentityResult result)
    {
        if (!result.Succeeded)
        {
            throw new InvalidOperationException(
                $"The role was not changed: {string.Join(", ", result.Errors.Select(error => error.Code))}");
        }
    }
}
