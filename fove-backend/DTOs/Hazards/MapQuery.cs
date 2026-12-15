using System.ComponentModel.DataAnnotations;
using fove_backend.Models;

namespace fove_backend.DTOs.Hazards;

/// <summary>How far a hazard has been confirmed, in terms everyone understands.</summary>
public enum HazardStage
{
    Reported,
    Verified,
    Resolved
}

public class MapQuery : IValidatableObject
{
    [Required, Range(-90.0, 90.0)]
    public double? South { get; set; }

    [Required, Range(-180.0, 180.0)]
    public double? West { get; set; }

    [Required, Range(-90.0, 90.0)]
    public double? North { get; set; }

    [Required, Range(-180.0, 180.0)]
    public double? East { get; set; }

    public int? CategoryId { get; set; }

    [EnumDataType(typeof(HazardSeverity))]
    public HazardSeverity? Severity { get; set; }

    /// <summary>Leave out for every hazard that is still open.</summary>
    [EnumDataType(typeof(HazardStage))]
    public HazardStage? Stage { get; set; }

    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        if (South > North || West > East)
        {
            yield return new ValidationResult(
                "South must be below north, and west must be left of east.",
                [nameof(South), nameof(West)]);
        }
    }
}
