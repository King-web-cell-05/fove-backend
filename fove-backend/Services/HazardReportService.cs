using fove_backend.Data;
using fove_backend.DTOs.Reports;
using fove_backend.Models;
using Microsoft.EntityFrameworkCore;

namespace fove_backend.Services;

public class HazardReportService(AppDbContext db, TimeProvider clock)
{
    public async Task<IReadOnlyList<CategoryResponse>> GetCategoriesAsync(
        CancellationToken cancellationToken) =>
        await db.HazardCategories
            .OrderBy(category => category.Id)
            .Select(category => new CategoryResponse(category.Id, category.Name))
            .ToListAsync(cancellationToken);

    /// <summary>Returns null when the category does not exist.</summary>
    public async Task<Guid?> CreateAsync(
        CreateReportRequest request,
        string reporterId,
        CancellationToken cancellationToken)
    {
        var categoryId = request.CategoryId!.Value;
        if (!await db.HazardCategories.AnyAsync(
                category => category.Id == categoryId,
                cancellationToken))
        {
            return null;
        }

        var now = clock.GetUtcNow();
        var roadName = Clean(request.RoadName ?? string.Empty);

        var report = new HazardReport
        {
            Id = Guid.CreateVersion7(now),
            ReporterId = reporterId,
            Title = Clean(request.Title),
            Description = Clean(request.Description),
            Severity = request.Severity!.Value,
            Latitude = request.Latitude!.Value,
            Longitude = request.Longitude!.Value,
            CreatedAt = now
        };

        db.Hazards.Add(new Hazard
        {
            Id = Guid.CreateVersion7(now),
            CategoryId = categoryId,
            Severity = report.Severity,
            Status = HazardStatus.Submitted,
            RoadName = roadName.Length == 0 ? null : roadName,
            Latitude = report.Latitude,
            Longitude = report.Longitude,
            CreatedAt = now,
            Reports = [report],
            StatusChanges =
            [
                new HazardStatusChange
                {
                    Id = Guid.CreateVersion7(now),
                    Status = HazardStatus.Submitted,
                    ChangedById = reporterId,
                    ChangedAt = now
                }
            ]
        });

        // One save is one transaction: all three rows are stored, or none.
        await db.SaveChangesAsync(cancellationToken);
        return report.Id;
    }

    public async Task<ReportCounts> CountOwnAsync(
        string reporterId,
        CancellationToken cancellationToken)
    {
        var counts = await db.HazardReports
            .Where(report => report.ReporterId == reporterId)
            .GroupBy(report => report.Hazard.Status)
            .Select(group => new { Status = group.Key, Count = group.Count() })
            .ToDictionaryAsync(group => group.Status, group => group.Count, cancellationToken);

        int Of(params HazardStatus[] statuses) =>
            statuses.Sum(status => counts.GetValueOrDefault(status));

        return new ReportCounts(
            counts.Values.Sum(),
            Of(HazardStatus.Submitted, HazardStatus.UnderReview, HazardStatus.FurtherInspection),
            Of(HazardStatus.Verified, HazardStatus.InProgress),
            Of(HazardStatus.Resolved),
            Of(HazardStatus.Rejected));
    }

    public async Task<PagedResponse<ReportSummary>> GetOwnAsync(
        ReportListQuery query,
        string reporterId,
        CancellationToken cancellationToken)
    {
        var reports = db.HazardReports.Where(report => report.ReporterId == reporterId);

        if (query.Status is { } status)
        {
            reports = reports.Where(report => report.Hazard.Status == status);
        }

        var totalCount = await reports.CountAsync(cancellationToken);

        // Version 7 ids begin with the creation time, so this is newest first.
        var items = await reports
            .OrderByDescending(report => report.Id)
            .Skip((query.Page - 1) * query.PageSize)
            .Take(query.PageSize)
            .Select(report => new ReportSummary(
                report.Id,
                report.Title,
                report.Hazard.Category.Name,
                report.Severity,
                report.Hazard.Status,
                report.Hazard.RoadName,
                report.CreatedAt))
            .ToListAsync(cancellationToken);

        return new PagedResponse<ReportSummary>(
            items,
            query.Page,
            query.PageSize,
            totalCount);
    }

    /// <summary>
    /// Returns null when the report does not exist or belongs to someone else.
    /// </summary>
    public Task<ReportDetails?> FindOwnAsync(
        Guid id,
        string reporterId,
        CancellationToken cancellationToken) =>
        db.HazardReports
            .Where(report => report.Id == id && report.ReporterId == reporterId)
            .Select(report => new ReportDetails(
                report.Id,
                report.Title,
                report.Description,
                report.Hazard.Category.Name,
                report.Severity,
                report.Hazard.Status,
                report.Hazard.RoadName,
                report.Latitude,
                report.Longitude,
                report.CreatedAt,
                report.Hazard.StatusChanges
                    .OrderBy(change => change.Id)
                    .Select(change => new StatusChangeResponse(
                        change.Status,
                        change.ChangedAt))
                    .ToList(),
                report.Photos
                    .OrderBy(photo => photo.Id)
                    .Select(photo => new PhotoResponse(
                        photo.Id,
                        photo.Width,
                        photo.Height))
                    .ToList()))
            .AsSplitQuery()
            .SingleOrDefaultAsync(cancellationToken);

    // PostgreSQL text cannot contain the null character.
    private static string Clean(string value) => value.Replace("\0", "").Trim();
}
