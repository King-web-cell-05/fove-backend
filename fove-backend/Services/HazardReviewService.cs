using fove_backend.Data;
using fove_backend.DTOs.Admin;
using fove_backend.DTOs.Reports;
using fove_backend.Models;
using fove_backend.Services.Email;
using fove_backend.Services.Photos;
using Microsoft.EntityFrameworkCore;

namespace fove_backend.Services;

public enum ReviewStatus
{
    Saved,
    NotFound,
    UnknownCategory,
    NotAllowed,
    ChangedBySomeoneElse
}

/// <summary>Everything admins do with hazards. Only AdminController may use this.</summary>
public class HazardReviewService(
    AppDbContext db,
    IPhotoStorage storage,
    IEmailQueue emails,
    IHazardNewsQueue news,
    ReporterTrustService trust,
    TimeProvider clock,
    ILogger<HazardReviewService> logger)
{
    /// <summary>Which steps make sense. A hazard must be verified before it can be resolved.</summary>
    private static HazardStatus[] NextAfter(HazardStatus status) => status switch
    {
        HazardStatus.Submitted =>
            [HazardStatus.Verified, HazardStatus.UnderReview, HazardStatus.FurtherInspection, HazardStatus.Rejected],
        HazardStatus.UnderReview =>
            [HazardStatus.Verified, HazardStatus.FurtherInspection, HazardStatus.Rejected],
        HazardStatus.FurtherInspection =>
            [HazardStatus.Verified, HazardStatus.UnderReview, HazardStatus.Rejected],
        HazardStatus.Verified =>
            [HazardStatus.InProgress, HazardStatus.Resolved, HazardStatus.FurtherInspection],
        HazardStatus.InProgress => [HazardStatus.Resolved, HazardStatus.Verified],
        // Mistakes can be undone, and a repaired road can break again
        HazardStatus.Resolved => [HazardStatus.Verified],
        HazardStatus.Rejected => [HazardStatus.UnderReview],
        _ => []
    };

    private static HazardStatus[] StatusesOf(ReviewStage stage) => stage switch
    {
        ReviewStage.Waiting =>
            [HazardStatus.Submitted, HazardStatus.UnderReview, HazardStatus.FurtherInspection],
        ReviewStage.Verified => [HazardStatus.Verified, HazardStatus.InProgress],
        ReviewStage.Resolved => [HazardStatus.Resolved],
        _ => [HazardStatus.Rejected]
    };

    private IQueryable<Hazard> MaybeFixed => db.Hazards.Where(hazard =>
        HazardMapService.Open.Contains(hazard.Status)
        && hazard.Confirmations.Count(answer => !answer.StillThere) >= HazardConfirmation.EnoughToDoubt
        && hazard.Confirmations.Count(answer => !answer.StillThere)
            > hazard.Confirmations.Count(answer => answer.StillThere));

    public async Task<ReviewCounts> CountAsync(CancellationToken cancellationToken)
    {
        var counts = await db.Hazards
            .GroupBy(hazard => hazard.Status)
            .Select(group => new { Status = group.Key, Count = group.Count() })
            .ToDictionaryAsync(group => group.Status, group => group.Count, cancellationToken);

        int Of(ReviewStage stage) =>
            StatusesOf(stage).Sum(status => counts.GetValueOrDefault(status));

        return new ReviewCounts(
            Of(ReviewStage.Waiting),
            await MaybeFixed.CountAsync(cancellationToken),
            Of(ReviewStage.Verified),
            Of(ReviewStage.Resolved),
            Of(ReviewStage.Rejected));
    }

    public async Task<PagedResponse<ReviewSummary>> ListAsync(
        ReviewListQuery query,
        CancellationToken cancellationToken)
    {
        var statuses = StatusesOf(query.Stage);
        var hazards = query.Stage == ReviewStage.MaybeFixed
            ? MaybeFixed
            : db.Hazards.Where(hazard => statuses.Contains(hazard.Status));
        var totalCount = await hazards.CountAsync(cancellationToken);

        var trusted = query.Stage == ReviewStage.Waiting
            ? await trust.FindTrustedAsync(cancellationToken)
            : [];

        // Version 7 ids begin with the creation time. In the queue, reports from trusted
        // people come first and then whoever waits longest. Everything else is newest first.
        hazards = query.Stage == ReviewStage.Waiting
            ? hazards
                .OrderByDescending(hazard =>
                    hazard.Reports.Any(report => trusted.Contains(report.ReporterId!)))
                .ThenBy(hazard => hazard.Id)
            : hazards.OrderByDescending(hazard => hazard.Id);

        var items = await hazards
            .Skip((query.Page - 1) * query.PageSize)
            .Take(query.PageSize)
            .Select(hazard => new ReviewSummary(
                hazard.Id,
                hazard.Reports.OrderBy(report => report.Id).Select(report => report.Title).First(),
                hazard.CategoryId,
                hazard.Category.Name,
                hazard.Severity,
                hazard.Status,
                hazard.RoadName,
                hazard.Reports.SelectMany(report => report.Photos).Count(),
                hazard.Reports.Count,
                hazard.Reports.Any(report => trusted.Contains(report.ReporterId!)),
                hazard.CreatedAt))
            .ToListAsync(cancellationToken);

        return new PagedResponse<ReviewSummary>(items, query.Page, query.PageSize, totalCount);
    }

    public async Task<ReviewDetails?> FindAsync(Guid id, CancellationToken cancellationToken)
    {
        var hazard = await db.Hazards
            .Where(hazard => hazard.Id == id)
            .Select(hazard => new ReviewDetails(
                hazard.Id,
                hazard.CategoryId,
                hazard.Category.Name,
                hazard.Severity,
                hazard.Status,
                hazard.RoadName,
                hazard.Latitude,
                hazard.Longitude,
                hazard.CreatedAt,
                hazard.Reports
                    .OrderBy(report => report.Id)
                    .Select(report => new ReviewReport(
                        report.Id,
                        report.Title,
                        report.Description,
                        report.Severity,
                        db.Users
                            .Where(user => user.Id == report.ReporterId)
                            .Select(user => user.FullName)
                            .FirstOrDefault(),
                        report.CreatedAt,
                        report.SeenAt,
                        report.Photos
                            .OrderBy(photo => photo.Id)
                            .Select(photo => new PhotoResponse(photo.Id, photo.Width, photo.Height))
                            .ToList(),
                        null))
                    .ToList(),
                hazard.StatusChanges
                    .OrderBy(change => change.Id)
                    .Select(change => new ReviewChange(
                        change.Status,
                        db.Users
                            .Where(user => user.Id == change.ChangedById)
                            .Select(user => user.FullName)
                            .FirstOrDefault(),
                        change.ChangedAt))
                    .ToList(),
                Array.Empty<HazardStatus>(),
                hazard.Confirmations.Count(answer => answer.StillThere),
                hazard.Confirmations.Count(answer => !answer.StillThere),
                false))
            .AsSplitQuery()
            .SingleOrDefaultAsync(cancellationToken);

        if (hazard is null)
        {
            return null;
        }

        var reporters = await db.HazardReports
            .Where(report => report.HazardId == id && report.ReporterId != null)
            .ToDictionaryAsync(report => report.Id, report => report.ReporterId!, cancellationToken);
        var levels = await trust.FindAsync([.. reporters.Values], cancellationToken);

        return hazard with
        {
            Reports = [.. hazard.Reports.Select(report => report with
            {
                Trust = reporters.TryGetValue(report.Id, out var reporterId)
                    ? levels.GetValueOrDefault(reporterId)
                    : null
            })],
            NextStatuses = NextAfter(hazard.Status),
            MayBeFixed = HazardMapService.Open.Contains(hazard.Status)
                && HazardCrowdService.MayBeFixed(hazard.StillThere, hazard.Gone)
        };
    }

    public async Task<ReviewStatus> ReviewAsync(
        Guid id,
        ReviewRequest request,
        string adminId,
        CancellationToken cancellationToken)
    {
        var current = request.CurrentStatus!.Value;
        var next = request.Status!.Value;
        var categoryId = request.CategoryId!.Value;
        var severity = request.Severity!.Value;

        if (!await db.Hazards.AnyAsync(hazard => hazard.Id == id, cancellationToken))
        {
            return ReviewStatus.NotFound;
        }

        if (!await db.HazardCategories.AnyAsync(
                category => category.Id == categoryId,
                cancellationToken))
        {
            return ReviewStatus.UnknownCategory;
        }

        if (next != current && !NextAfter(current).Contains(next))
        {
            return ReviewStatus.NotAllowed;
        }

        // The change and its history are saved together or not at all.
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);

        // Checking the status inside the update means that two admins can never
        // both decide about the same hazard.
        var updated = await db.Hazards
            .Where(hazard => hazard.Id == id && hazard.Status == current)
            .ExecuteUpdateAsync(
                set => set
                    .SetProperty(hazard => hazard.Status, next)
                    .SetProperty(hazard => hazard.CategoryId, categoryId)
                    .SetProperty(hazard => hazard.Severity, severity),
                cancellationToken);
        if (updated == 0)
        {
            return ReviewStatus.ChangedBySomeoneElse;
        }

        if (next != current)
        {
            var now = clock.GetUtcNow();
            db.Add(new HazardStatusChange
            {
                Id = Guid.CreateVersion7(now),
                HazardId = id,
                Status = next,
                ChangedById = adminId,
                ChangedAt = now
            });
            await db.SaveChangesAsync(cancellationToken);
        }

        // The admin has now decided about what people said. After a repair, or when
        // a closed hazard opens again, older answers say nothing about today.
        if (next != current || request.StillThere)
        {
            var startsOver = next != current && (IsClosed(current) || IsClosed(next));
            await db.HazardConfirmations
                .Where(answer => answer.HazardId == id && (startsOver || !answer.StillThere))
                .ExecuteDeleteAsync(cancellationToken);
        }

        await transaction.CommitAsync(cancellationToken);
        logger.LogInformation(
            "Admin {AdminId} reviewed hazard {HazardId}: {From} to {To}, category {CategoryId}, severity {Severity}.",
            adminId,
            id,
            current,
            next,
            categoryId,
            severity);

        if (next != current)
        {
            // The decision is saved, so people hear about it even if the admin has left.
            await TellReportersAsync(id, next, CancellationToken.None);
            news.Add(new HazardNews(id));
        }

        return ReviewStatus.Saved;
    }

    private static bool IsClosed(HazardStatus status) =>
        !HazardMapService.Open.Contains(status);

    /// <summary>One email for each person, about their own report.</summary>
    private async Task TellReportersAsync(
        Guid id,
        HazardStatus status,
        CancellationToken cancellationToken)
    {
        var reporters = await (
            from report in db.HazardReports
            join user in db.Users on report.ReporterId equals user.Id
            where report.HazardId == id && user.EmailConfirmed && !user.IsSuspended
            orderby report.Id
            select new { user.Id, user.Email, user.FullName, report.Title })
            .ToListAsync(cancellationToken);

        foreach (var reporter in reporters.DistinctBy(reporter => reporter.Id))
        {
            var message = ReportStatusEmail.Create(
                reporter.Email!, reporter.FullName, reporter.Title, status);
            if (message is not null)
            {
                emails.Add(message);
            }
        }
    }

    public async Task<Stream?> OpenPhotoAsync(
        Guid id,
        Guid photoId,
        CancellationToken cancellationToken) =>
        await db.HazardReports.AnyAsync(
            report => report.HazardId == id && report.Photos.Any(photo => photo.Id == photoId),
            cancellationToken)
            ? await storage.OpenReadAsync(photoId, cancellationToken)
            : null;
}
