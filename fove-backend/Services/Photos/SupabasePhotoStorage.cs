using System.Net;
using System.Net.Http.Headers;

namespace fove_backend.Services.Photos;

/// <summary>
/// Keeps photos in a private Supabase bucket. Online servers lose their own files
/// at every restart. People still get photos only through the API, which checks
/// who is asking.
/// </summary>
public class SupabasePhotoStorage(
    HttpClient http,
    IConfiguration configuration,
    ILogger<SupabasePhotoStorage> logger)
    : IPhotoStorage
{
    private readonly string _bucket = configuration["PhotoStorage:Bucket"] ?? "report-photos";

    private string PathFor(Guid photoId) => $"{_bucket}/{photoId:N}.jpg";

    public async Task SaveAsync(Guid photoId, byte[] jpeg, CancellationToken cancellationToken)
    {
        using var content = new ByteArrayContent(jpeg);
        content.Headers.ContentType = new MediaTypeHeaderValue("image/jpeg");

        using var response = await http.PostAsync(
            $"storage/v1/object/{PathFor(photoId)}",
            content,
            cancellationToken);
        response.EnsureSuccessStatusCode();
    }

    public async Task<Stream?> OpenReadAsync(Guid photoId, CancellationToken cancellationToken)
    {
        using var response = await http.GetAsync(
            $"storage/v1/object/authenticated/{PathFor(photoId)}",
            cancellationToken);

        // Supabase answers 400 for a missing file
        if (response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.BadRequest)
        {
            logger.LogWarning("Photo {PhotoId} was not found in storage", photoId);
            return null;
        }

        response.EnsureSuccessStatusCode();
        return new MemoryStream(await response.Content.ReadAsByteArrayAsync(cancellationToken));
    }

    /// <summary>
    /// Only cleans up after a failed upload, so a failure here is logged and must
    /// not hide the first problem.
    /// </summary>
    public async Task DeleteAsync(Guid photoId)
    {
        try
        {
            using var response = await http.DeleteAsync($"storage/v1/object/{PathFor(photoId)}");
            if (!response.IsSuccessStatusCode)
            {
                logger.LogWarning(
                    "Photo {PhotoId} was not deleted from storage: {Status}",
                    photoId,
                    (int)response.StatusCode);
            }
        }
        catch (Exception exception) when (exception is HttpRequestException or OperationCanceledException)
        {
            logger.LogWarning(exception, "Photo {PhotoId} was not deleted from storage", photoId);
        }
    }
}
