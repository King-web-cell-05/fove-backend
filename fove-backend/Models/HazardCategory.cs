namespace fove_backend.Models;

public class HazardCategory
{
    /// <summary>The name of the category that gets worse when it rains.</summary>
    public const string Flooding = "Flooding";

    public int Id { get; set; }

    public string Name { get; set; } = string.Empty;
}
