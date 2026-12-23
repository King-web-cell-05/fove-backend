using System.ComponentModel.DataAnnotations;
using fove_backend.DTOs.Reports;
using fove_backend.Models;
using fove_backend.Services;

namespace fove_backend.DTOs.Admin;

public enum ReviewStage
{
    Waiting,
    /// <summary>Open, but enough people say that it is fixed.</summary>
    MaybeFixed,
    Verified,
    Resolved,
    Rejected
}

public class ReviewListQuery
{
    [EnumDataType(typeof(ReviewStage))]
    public ReviewStage Stage { get; set; } = ReviewStage.Waiting;

    [Range(1, 100_000)]
    public int Page { get; set; } = 1;

    [Range(1, 100)]
    public int PageSize { get; set; } = 20;
}

public class ReviewRequest
{
    /// <summary>The status the admin was looking at, to notice changes by someone else.</summary>
    [Required]
    [EnumDataType(typeof(HazardStatus))]
    public HazardStatus? CurrentStatus { get; set; }

    /// <summary>The same as the current status when only correcting the details.</summary>
    [Required]
    [EnumDataType(typeof(HazardStatus))]
    public HazardStatus? Status { get; set; }

    [Required]
    public int? CategoryId { get; set; }

    [Required]
    [EnumDataType(typeof(HazardSeverity))]
    public HazardSeverity? Severity { get; set; }

    /// <summary>The admin checked it: the people who said it is fixed were wrong.</summary>
    public bool StillThere { get; set; }
}

/// <param name="Title">From the first report about this hazard.</param>
/// <param name="FromTrusted">Admins agreed with one of the reporters most of the time.</param>
public record ReviewSummary(
    Guid Id,
    string Title,
    int CategoryId,
    string Category,
    HazardSeverity Severity,
    HazardStatus Status,
    string? RoadName,
    int PhotoCount,
    int ReportCount,
    bool FromTrusted,
    DateTimeOffset CreatedAt);

public record ReviewCounts(int Waiting, int MaybeFixed, int Verified, int Resolved, int Rejected);

public record ReviewDetails(
    Guid Id,
    int CategoryId,
    string Category,
    HazardSeverity Severity,
    HazardStatus Status,
    string? RoadName,
    double Latitude,
    double Longitude,
    DateTimeOffset CreatedAt,
    IReadOnlyList<ReviewReport> Reports,
    IReadOnlyList<ReviewChange> StatusHistory,
    IReadOnlyList<HazardStatus> NextStatuses,
    int StillThere,
    int Gone,
    bool MayBeFixed);

/// <summary>
/// What one person sent. It never changes, also not after corrections. The name is
/// null when that person deleted their account.
/// </summary>
/// <param name="SeenAt">Set when the report waited on the phone for a network.</param>
public record ReviewReport(
    Guid Id,
    string Title,
    string Description,
    HazardSeverity Severity,
    string? ReporterName,
    DateTimeOffset CreatedAt,
    DateTimeOffset? SeenAt,
    IReadOnlyList<PhotoResponse> Photos,
    ReporterTrust? Trust = null);

public record ReviewChange(HazardStatus Status, string? ChangedBy, DateTimeOffset ChangedAt);
