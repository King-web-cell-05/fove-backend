namespace fove_backend.Services.Photos;

/// <summary>
/// Where photo files live. Replace the local version with cloud storage later
/// without changing the rest of the API.
/// </summary>
public interface IPhotoStorage
{
    Task SaveAsync(Guid photoId, byte[] jpeg, CancellationToken cancellationToken);

    /// <summary>Returns null when the file is missing.</summary>
    Stream? OpenRead(Guid photoId);

    void Delete(Guid photoId);
}
