using fove_backend.Data;
using fove_backend.DTOs.Reports;
using fove_backend.Models;
using Microsoft.EntityFrameworkCore;

namespace fove_backend.Services.Photos;

public enum AddPhotoStatus
{
    Added,
    ReportNotFound,
    ReportClosed,
    LimitReached,
    InvalidImage
}

public record AddPhotoResult(AddPhotoStatus Status, PhotoResponse? Photo = null);

public class ReportPhotoService(
    AppDbContext db,
    IPhotoStorage storage,
    PhotoProcessor processor,
    TimeProvider clock)
{
    public const int MaxPhotosPerReport = 4;
    public const int MaxUploadBytes = 10 * 1024 * 1024;

    /// <summary>
    /// Checks everything that does not need the image, so a refused upload
    /// costs as little as possible. Returns Added when the upload may continue.
    /// </summary>
    public async Task<AddPhotoStatus> CheckAsync(
        Guid reportId,
        string reporterId,
        CancellationToken cancellationToken)
    {
        var report = await db.HazardReports
            .Where(report => report.Id == reportId && report.ReporterId == reporterId)
            .Select(report => new { report.Hazard.Status, PhotoCount = report.Photos.Count })
            .SingleOrDefaultAsync(cancellationToken);

        return report switch
        {
            null => AddPhotoStatus.ReportNotFound,
            { Status: HazardStatus.Resolved or HazardStatus.Rejected } =>
                AddPhotoStatus.ReportClosed,
            { PhotoCount: >= MaxPhotosPerReport } => AddPhotoStatus.LimitReached,
            _ => AddPhotoStatus.Added
        };
    }

    public async Task<AddPhotoResult> AddAsync(
        Guid reportId,
        byte[] upload,
        CancellationToken cancellationToken)
    {
        var processed = await processor.ProcessAsync(upload, cancellationToken);
        if (processed is null)
        {
            return new AddPhotoResult(AddPhotoStatus.InvalidImage);
        }

        var now = clock.GetUtcNow();
        var photo = new ReportPhoto
        {
            Id = Guid.CreateVersion7(now),
            ReportId = reportId,
            Width = processed.Width,
            Height = processed.Height,
            SizeInBytes = processed.Jpeg.Length,
            CreatedAt = now
        };

        // Save the file first. If the database then fails, remove the file, so
        // neither side is left pointing at something that does not exist.
        try
        {
            await storage.SaveAsync(photo.Id, processed.Jpeg, cancellationToken);
            db.ReportPhotos.Add(photo);
            await db.SaveChangesAsync(cancellationToken);
        }
        catch
        {
            storage.Delete(photo.Id);
            throw;
        }

        return new AddPhotoResult(
            AddPhotoStatus.Added,
            new PhotoResponse(photo.Id, photo.Width, photo.Height));
    }

    /// <summary>Returns null unless the photo is on one of this user's reports.</summary>
    public async Task<Stream?> OpenOwnAsync(
        Guid reportId,
        Guid photoId,
        string reporterId,
        CancellationToken cancellationToken)
    {
        var allowed = await db.HazardReports.AnyAsync(
            report => report.Id == reportId
                && report.ReporterId == reporterId
                && report.Photos.Any(photo => photo.Id == photoId),
            cancellationToken);

        return allowed ? storage.OpenRead(photoId) : null;
    }
}
