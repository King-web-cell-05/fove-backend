using fove_backend.Data;
using fove_backend.Models;
using Microsoft.EntityFrameworkCore;

namespace fove_backend.Services;

public enum TrustLevel
{
    /// <summary>Too few decided reports to say anything.</summary>
    New,
    Trusted,
    Mixed,
    Low
}

/// <param name="Accepted">Reports that an admin verified.</param>
/// <param name="Rejected">Reports that an admin rejected.</param>
public record ReporterTrust(TrustLevel Level, int Accepted, int Rejected);

/// <summary>
/// How often admins agreed with someone. It only sorts the queue and decides how soon
/// others are warned. It never verifies a hazard: an admin always does that.
/// </summary>
public class ReporterTrustService(AppDbContext db)
{
    public const int EnoughDecisions = 3;

    private static readonly HazardStatus[] Accepted =
        [HazardStatus.Verified, HazardStatus.InProgress, HazardStatus.Resolved];

    private sealed record Row(string Id, int Accepted, int Rejected);

    // Joining a hazard that was already verified proves nothing, so it does not count.
    private IQueryable<Row> Rows => db.HazardReports
        .Where(report => report.ReporterId != null)
        .Select(report => new
        {
            Id = report.ReporterId!,
            Accepted = Accepted.Contains(report.Hazard.Status)
                && report.Hazard.StatusChanges.Any(change =>
                    change.Status == HazardStatus.Verified
                    && change.ChangedAt >= report.CreatedAt)
                && !report.Hazard.StatusChanges.Any(change =>
                    change.Status == HazardStatus.Verified
                    && change.ChangedAt < report.CreatedAt) ? 1 : 0,
            Rejected = report.Hazard.Status == HazardStatus.Rejected ? 1 : 0
        })
        .GroupBy(report => report.Id)
        .Select(group => new Row(
            group.Key,
            group.Sum(report => report.Accepted),
            group.Sum(report => report.Rejected)));

    public async Task<IReadOnlyDictionary<string, ReporterTrust>> FindAsync(
        IReadOnlyCollection<string> userIds,
        CancellationToken cancellationToken) =>
        (await Rows.ToListAsync(cancellationToken))
            .Where(row => userIds.Contains(row.Id))
            .ToDictionary(
                row => row.Id,
                row => new ReporterTrust(LevelOf(row.Accepted, row.Rejected), row.Accepted, row.Rejected));

    public async Task<IReadOnlyList<string>> FindTrustedAsync(CancellationToken cancellationToken) =>
        [.. (await Rows.ToListAsync(cancellationToken))
            .Where(row => LevelOf(row.Accepted, row.Rejected) == TrustLevel.Trusted)
            .Select(row => row.Id)];

    public static TrustLevel LevelOf(int accepted, int rejected)
    {
        var decided = accepted + rejected;
        return decided < EnoughDecisions ? TrustLevel.New
            : accepted * 5 >= decided * 4 ? TrustLevel.Trusted
            : accepted * 2 < decided ? TrustLevel.Low
            : TrustLevel.Mixed;
    }
}
