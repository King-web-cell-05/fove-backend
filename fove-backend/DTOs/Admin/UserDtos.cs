using System.ComponentModel.DataAnnotations;

namespace fove_backend.DTOs.Admin;

public class UserListQuery
{
    /// <summary>Leave out to see everyone.</summary>
    public bool? Verified { get; set; }

    /// <summary>Part of a name or email.</summary>
    [StringLength(100)]
    public string? Search { get; set; }

    [Range(1, 100_000)]
    public int Page { get; set; } = 1;

    [Range(1, 100)]
    public int PageSize { get; set; } = 20;
}

public class SuspensionRequest
{
    [Required]
    public bool? Suspended { get; set; }
}

public record UserSummary(
    string Id,
    string FullName,
    string Email,
    bool IsVerified,
    bool IsSuspended,
    bool IsAdmin,
    int ReportCount,
    DateTimeOffset CreatedAt);

public record UserCounts(int Total, int Verified, int Unverified);
