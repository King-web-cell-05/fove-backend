using System.ComponentModel.DataAnnotations;

namespace fove_backend.DTOs.Weather;

public class WeatherQuery
{
    // The same rough box around Nigeria that reports use
    [Required]
    [Range(4.0, 14.0, ErrorMessage = "Weather is only available in Nigeria.")]
    public double? Latitude { get; set; }

    [Required]
    [Range(2.5, 15.0, ErrorMessage = "Weather is only available in Nigeria.")]
    public double? Longitude { get; set; }
}
