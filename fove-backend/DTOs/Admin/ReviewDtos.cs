using System.ComponentModel.DataAnnotations;
using fove_backend.DTOs.Reports;
using fove_backend.Models;

namespace fove_backend.DTOs.Admin;

public enum ReviewStage
{
    Waiting,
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
}

/// <param name="Title">From the first report about this hazard.</param>
public record ReviewSummary(
    Guid Id,
    string Title,
    string Category,
    HazardSeverity Severity,
    HazardStatus Status,
    string? RoadName,
    int PhotoCount,
    DateTimeOffset CreatedAt);

public record ReviewCounts(int Waiting, int Verified, int Resolved, int Rejected);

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
    IReadOnlyList<HazardStatus> NextStatuses);

/// <summary>What one person sent. It never changes, also not after corrections.</summary>
public record ReviewReport(
    Guid Id,
    string Title,
    string Description,
    HazardSeverity Severity,
    string ReporterName,
    DateTimeOffset CreatedAt,
    IReadOnlyList<PhotoResponse> Photos);

public record ReviewChange(HazardStatus Status, string ChangedBy, DateTimeOffset ChangedAt);
