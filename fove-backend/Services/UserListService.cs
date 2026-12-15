using fove_backend.Data;
using fove_backend.DTOs.Admin;
using fove_backend.DTOs.Reports;
using fove_backend.Models;
using Microsoft.EntityFrameworkCore;

namespace fove_backend.Services;

/// <summary>Lists accounts for admins. Only AdminUsersController may use this.</summary>
public class UserListService(AppDbContext db)
{
    public async Task<UserCounts> CountAsync(CancellationToken cancellationToken)
    {
        var total = await db.Users.CountAsync(cancellationToken);
        var verified = await db.Users.CountAsync(user => user.EmailConfirmed, cancellationToken);
        return new UserCounts(total, verified, total - verified);
    }

    public async Task<PagedResponse<UserSummary>> ListAsync(
        UserListQuery query,
        CancellationToken cancellationToken)
    {
        var users = db.Users.AsQueryable();

        if (query.Verified is { } verified)
        {
            users = users.Where(user => user.EmailConfirmed == verified);
        }

        // PostgreSQL text cannot contain the null character.
        var search = query.Search?.Replace("\0", "").Trim().ToUpperInvariant();
        if (!string.IsNullOrEmpty(search))
        {
            users = users.Where(user =>
                user.NormalizedEmail!.Contains(search)
                || user.FullName.ToUpper().Contains(search));
        }

        var totalCount = await users.CountAsync(cancellationToken);

        // Only the listed fields leave the database, never password details.
        var items = await users
            .OrderByDescending(user => user.CreatedAt)
            .ThenBy(user => user.Id)
            .Skip((query.Page - 1) * query.PageSize)
            .Take(query.PageSize)
            .Select(user => new UserSummary(
                user.Id,
                user.FullName,
                user.Email!,
                user.EmailConfirmed,
                user.IsSuspended,
                db.UserRoles.Any(userRole =>
                    userRole.UserId == user.Id
                    && db.Roles.Any(role =>
                        role.Id == userRole.RoleId && role.Name == AppRoles.Admin)),
                db.HazardReports.Count(report => report.ReporterId == user.Id),
                user.CreatedAt))
            .ToListAsync(cancellationToken);

        return new PagedResponse<UserSummary>(items, query.Page, query.PageSize, totalCount);
    }
}
