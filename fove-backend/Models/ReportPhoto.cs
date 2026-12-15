namespace fove_backend.Models;

/// <summary>
/// Describes a stored photo. The image itself is a file, not a database value.
/// </summary>
public class ReportPhoto
{
    // Also names the stored file, so no user-provided name is ever used.
    public Guid Id { get; set; }

    public Guid ReportId { get; set; }

    public int Width { get; set; }

    public int Height { get; set; }

    public int SizeInBytes { get; set; }

    public DateTimeOffset CreatedAt { get; set; }
}
