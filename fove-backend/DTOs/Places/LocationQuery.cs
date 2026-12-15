using System.ComponentModel.DataAnnotations;

namespace fove_backend.DTOs.Places;

public class LocationQuery
{
    // The same rough box around Nigeria that reports use
    [Required]
    [Range(4.0, 14.0, ErrorMessage = "Choose a place in Nigeria.")]
    public double? Latitude { get; set; }

    [Required]
    [Range(2.5, 15.0, ErrorMessage = "Choose a place in Nigeria.")]
    public double? Longitude { get; set; }
}
