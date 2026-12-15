using fove_backend.Models;

namespace fove_backend.DTOs.Reports;

public record CategoryResponse(int Id, string Name);

public record ReportSummary(
    Guid Id,
    string Title,
    string Category,
    HazardSeverity Severity,
    HazardStatus Status,
    string? RoadName,
    DateTimeOffset CreatedAt);

public record ReportDetails(
    Guid Id,
    string Title,
    string Description,
    string Category,
    HazardSeverity Severity,
    HazardStatus Status,
    string? RoadName,
    double Latitude,
    double Longitude,
    DateTimeOffset CreatedAt,
    IReadOnlyList<StatusChangeResponse> StatusHistory,
    IReadOnlyList<PhotoResponse> Photos);

public record PhotoResponse(Guid Id, int Width, int Height);

public record StatusChangeResponse(HazardStatus Status, DateTimeOffset ChangedAt);

public record PagedResponse<T>(
    IReadOnlyList<T> Items,
    int Page,
    int PageSize,
    int TotalCount);

/// <param name="Waiting">Sent, but not verified or rejected yet.</param>
public record ReportCounts(int Total, int Waiting, int Verified, int Resolved, int Rejected);
