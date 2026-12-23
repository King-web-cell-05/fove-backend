namespace fove_backend.Models;

/// <summary>A place someone goes to often. Only that person can see it.</summary>
public class SavedPlace
{
    public Guid Id { get; set; }

    public string UserId { get; set; } = string.Empty;

    /// <summary>What the person calls it, such as "Home". Each person uses a label once.</summary>
    public string Label { get; set; } = string.Empty;

    public string PlaceName { get; set; } = string.Empty;

    public double Latitude { get; set; }

    public double Longitude { get; set; }

    public DateTimeOffset CreatedAt { get; set; }
}
