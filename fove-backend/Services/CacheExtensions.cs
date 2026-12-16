using Microsoft.Extensions.Caching.Memory;

namespace fove_backend.Services;

public static class CacheExtensions
{
    /// <summary>Counts as one entry towards the cache limit that Program.cs sets.</summary>
    public static void Keep<T>(this IMemoryCache cache, string key, T value, TimeSpan time) =>
        cache.Set(key, value, new MemoryCacheEntryOptions
        {
            AbsoluteExpirationRelativeToNow = time,
            Size = 1
        });
}
