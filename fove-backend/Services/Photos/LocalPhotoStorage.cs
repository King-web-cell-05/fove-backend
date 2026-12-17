namespace fove_backend.Services.Photos;

/// <summary>
/// Keeps photos in a private folder. It is not served as static files, so the
/// only way to a photo is through the API, which checks who is asking.
/// </summary>
public class LocalPhotoStorage(IConfiguration configuration, IHostEnvironment environment)
    : IPhotoStorage
{
    private readonly string _folder = Path.Combine(
        environment.ContentRootPath,
        configuration["PhotoStorage:Path"] ?? Path.Combine("App_Data", "photos"));

    private string PathFor(Guid photoId) => Path.Combine(_folder, $"{photoId:N}.jpg");

    public Task SaveAsync(Guid photoId, byte[] jpeg, CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(_folder);
        return File.WriteAllBytesAsync(PathFor(photoId), jpeg, cancellationToken);
    }

    public Task<Stream?> OpenReadAsync(Guid photoId, CancellationToken cancellationToken)
    {
        var path = PathFor(photoId);
        return Task.FromResult<Stream?>(File.Exists(path) ? File.OpenRead(path) : null);
    }

    public Task DeleteAsync(Guid photoId)
    {
        if (Directory.Exists(_folder))
        {
            File.Delete(PathFor(photoId));
        }

        return Task.CompletedTask;
    }
}
