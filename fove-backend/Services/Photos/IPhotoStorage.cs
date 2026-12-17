namespace fove_backend.Services.Photos;

/// <summary>Where photo files live: a local folder, or Supabase online.</summary>
public interface IPhotoStorage
{
    Task SaveAsync(Guid photoId, byte[] jpeg, CancellationToken cancellationToken);

    /// <summary>Returns null when the file is missing.</summary>
    Task<Stream?> OpenReadAsync(Guid photoId, CancellationToken cancellationToken);

    Task DeleteAsync(Guid photoId);
}
