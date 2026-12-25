namespace MVCBlog.Business.Caching;

/// <summary>
/// Abstraction for the distributed cache used by the blog (Redis in production,
/// an in-memory implementation when no Redis is configured).
/// </summary>
public interface ICacheService
{
    /// <summary>
    /// Gets a value indicating whether the cache backend is currently reachable.
    /// Callers may use this to bypass the cache without paying lock wait timeouts.
    /// </summary>
    bool IsAvailable { get; }

    /// <summary>
    /// Gets the cached value for the given key, or <c>null</c> when the key is not present.
    /// </summary>
    /// <typeparam name="T">The cached value type.</typeparam>
    /// <param name="key">The cache key.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The cached value or <c>null</c>.</returns>
    Task<T?> GetAsync<T>(string key, CancellationToken cancellationToken = default);

    /// <summary>
    /// Stores a value under the given key with an absolute expiration.
    /// </summary>
    /// <typeparam name="T">The value type.</typeparam>
    /// <param name="key">The cache key.</param>
    /// <param name="value">The value to store.</param>
    /// <param name="timeToLive">The time to live.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>A task representing the asynchronous operation.</returns>
    Task SetAsync<T>(string key, T value, TimeSpan timeToLive, CancellationToken cancellationToken = default);

    /// <summary>
    /// Removes the value with the given key.
    /// </summary>
    /// <param name="key">The cache key.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>A task representing the asynchronous operation.</returns>
    Task RemoveAsync(string key, CancellationToken cancellationToken = default);

    /// <summary>
    /// Gets the current version of a versioned cache group (0 when it was never incremented).
    /// </summary>
    /// <param name="versionKey">The version key.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The current version.</returns>
    Task<long> GetVersionAsync(string versionKey, CancellationToken cancellationToken = default);

    /// <summary>
    /// Atomically increments the version of a cache group. All keys built with the previous
    /// version become unreachable and expire on their own.
    /// </summary>
    /// <param name="versionKey">The version key.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The new version.</returns>
    Task<long> IncrementVersionAsync(string versionKey, CancellationToken cancellationToken = default);

    /// <summary>
    /// Tries to acquire a distributed lock (SET NX with expiry).
    /// </summary>
    /// <param name="lockKey">The lock key.</param>
    /// <param name="lockTimeout">The expiry of the lock; protects against crashed owners.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>A lock token when acquired, otherwise <c>null</c>.</returns>
    Task<string?> TryAcquireLockAsync(string lockKey, TimeSpan lockTimeout, CancellationToken cancellationToken = default);

    /// <summary>
    /// Releases a lock previously acquired with <see cref="TryAcquireLockAsync"/>.
    /// Only the owner (matching token) may release it.
    /// </summary>
    /// <param name="lockKey">The lock key.</param>
    /// <param name="lockToken">The token returned when the lock was acquired.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>A task representing the asynchronous operation.</returns>
    Task ReleaseLockAsync(string lockKey, string lockToken, CancellationToken cancellationToken = default);
}
