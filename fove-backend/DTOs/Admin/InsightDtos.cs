using System.ComponentModel.DataAnnotations;

namespace fove_backend.DTOs.Admin;

public class InsightsQuery
{
    /// <summary>Only hazards from the last days. Without it, all of them.</summary>
    [Range(1, 3650)]
    public int? Days { get; set; }
}

public record HazardWithoutState(Guid Id, double Latitude, double Longitude);

public class HazardStateRequest
{
    [Required]
    public Guid? HazardId { get; set; }

    [Required]
    [StringLength(100)]
    public string State { get; set; } = string.Empty;
}

/// <param name="WithoutState">Hazards whose state is not known yet.</param>
/// <param name="Severities">All four, the most serious first.</param>
/// <param name="Months">Up to the last 12, oldest first, whatever period was asked for.</param>
public record InsightsResponse(
    InsightTotals Totals,
    IReadOnlyList<RoadInsight> Roads,
    IReadOnlyList<StateInsight> States,
    int WithoutState,
    RepairInsight Repairs,
    IReadOnlyList<GroupInsight> Types,
    IReadOnlyList<GroupInsight> Severities,
    IReadOnlyList<MonthInsight> Months);

/// <param name="NotVerified">Reported, but nobody has checked them yet.</param>
public record InsightTotals(int NotVerified, int VerifiedOpen, int Resolved, int Rejected);

/// <param name="Score">Open verified hazards, counted 1 to 4 by severity.</param>
public record RoadInsight(
    string Name,
    string? State,
    int VerifiedOpen,
    int Severe,
    int NotVerified,
    int Score);

public record StateInsight(string State, int NotVerified, int VerifiedOpen, int Resolved);

/// <summary>The hazards of one type or one severity.</summary>
public record GroupInsight(string Name, int NotVerified, int VerifiedOpen, int Resolved);

/// <summary>One month in Nigerian time.</summary>
/// <param name="Month">The first day of the month.</param>
/// <param name="Reported">Hazards first reported in this month, without rejected ones.</param>
/// <param name="Resolved">Hazards marked as resolved in this month, whenever they were reported.</param>
public record MonthInsight(DateOnly Month, int Reported, int Resolved);

/// <summary>From the day FOVE verified a hazard until it was marked as resolved.</summary>
/// <param name="MedianDays">Half were faster and half slower. Null when nothing is resolved.</param>
/// <param name="OpenMedianDays">How long verified hazards that are still open have waited.</param>
public record RepairInsight(int Resolved, double? MedianDays, int StillOpen, double? OpenMedianDays);
