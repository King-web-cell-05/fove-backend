using System.ComponentModel.DataAnnotations;
using fove_backend.Models;

namespace fove_backend.DTOs.Reports;

// Status and reporter are deliberately missing: the server sets both.
// Numbers are nullable so that a missing value is an error instead of 0.
public class CreateReportRequest
{
    [Required(ErrorMessage = "Enter a title.")]
    [StringLength(120, MinimumLength = 5, ErrorMessage = "Use 5 to 120 characters.")]
    public string Title { get; set; } = string.Empty;

    [Required(ErrorMessage = "Describe the hazard.")]
    [StringLength(2000, MinimumLength = 10, ErrorMessage = "Use 10 to 2,000 characters.")]
    public string Description { get; set; } = string.Empty;

    [Required(ErrorMessage = "Choose a category.")]
    public int? CategoryId { get; set; }

    [Required(ErrorMessage = "Choose how severe the hazard is.")]
    public HazardSeverity? Severity { get; set; }

    [StringLength(200, ErrorMessage = "Use 200 characters or fewer.")]
    public string? RoadName { get; set; }

    // A rough box around Nigeria. It also catches swapped or empty coordinates.
    [Required(ErrorMessage = "Choose a location.")]
    [Range(4.0, 14.0, ErrorMessage = "Choose a location in Nigeria.")]
    public double? Latitude { get; set; }

    [Required(ErrorMessage = "Choose a location.")]
    [Range(2.5, 15.0, ErrorMessage = "Choose a location in Nigeria.")]
    public double? Longitude { get; set; }

    /// <summary>Set when the person says it is a hazard that is already known.</summary>
    public Guid? HazardId { get; set; }

    /// <summary>Sent again with the same value, a report is saved only once.</summary>
    public Guid? ClientId { get; set; }

    /// <summary>When it was seen, for a report that waited for a network.</summary>
    public DateTimeOffset? SeenAt { get; set; }
}
