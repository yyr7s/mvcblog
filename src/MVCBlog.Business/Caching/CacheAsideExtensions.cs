namespace MVCBlog.Business.Caching;

/// <summary>
/// Cache-Aside helpers with protection against cache penetration (negative caching)
/// and cache breakdown (mutex rebuild).
/// </summary>
public static class CacheAsideExtensions
{
    /// <summary>
    /// Reads a value from the cache; on a miss the value is loaded by <paramref name="factory"/>
    /// and written back to the cache.
    /// <para>
    /// A <c>null</c> result of the factory is cached as well (negative caching, using
    /// <paramref name="nullValueTimeToLive"/>) so that repeated lookups of a non-existing
    /// item do not hit the database again.
    /// </para>
    /// <para>
    /// Only one caller rebuilds a missing key: the others wait for the cache to be filled
    /// and fall back to the factory if the wait times out (degraded mode).
    /// </para>
    /// </summary>
    /// <typeparam name="T">The value type.</typeparam>
    /// <param name="cache">The cache service.</param>
    /// <param name="key">The cache key.</param>
    /// <param name="timeToLive">The time to live for non-null values.</param>
    /// <param name="nullValueTimeToLive">The time to live for cached <c>null</c> values.</param>
    /// <param name="factory">The factory that loads the value from the source of truth.</param>
    /// <param name="options">The cache options; defaults are used when <c>null</c>.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The cached or loaded value.</returns>
    public static async Task<T?> GetOrCreateAsync<T>(
        this ICacheService cache,
        string key,
        TimeSpan timeToLive,
        TimeSpan nullValueTimeToLive,
        Func<Task<T?>> factory,
        CacheOptions? options = null,
        CancellationToken cancellationToken = default)
        where T : class
    {
        if (!cache.IsAvailable)
        {
            return await factory();
        }

        var cached = await cache.GetAsync<CacheEntry<T>>(key, cancellationToken);
        if (cached != null)
        {
            return cached.HasValue ? cached.Value : null;
        }

        var lockKey = CacheKeys.Lock(key);
        var lockToken = await cache.TryAcquireLockAsync(lockKey, (options ?? new CacheOptions()).LockTimeout, cancellationToken);
        if (lockToken != null)
        {
            try
            {
                // Double-check: another request may have filled the cache while we acquired the lock.
                cached = await cache.GetAsync<CacheEntry<T>>(key, cancellationToken);
                if (cached != null)
                {
                    return cached.HasValue ? cached.Value : null;
                }

                var value = await factory();
                await cache.SetAsync(key, CacheEntry<T>.FromValue(value), value == null ? nullValueTimeToLive : timeToLive, cancellationToken);
                return value;
            }
            finally
            {
                // Release with CancellationToken.None: a cancelled request must still free the lock.
                await cache.ReleaseLockAsync(lockKey, lockToken, CancellationToken.None);
            }
        }

        // Another request is rebuilding this key: wait until the value is published.
        var effectiveOptions = options ?? new CacheOptions();
        var deadline = DateTimeOffset.UtcNow + effectiveOptions.LockWaitTimeout;
        while (DateTimeOffset.UtcNow < deadline && cache.IsAvailable)
        {
            await Task.Delay(effectiveOptions.LockPollInterval, cancellationToken);
            cached = await cache.GetAsync<CacheEntry<T>>(key, cancellationToken);
            if (cached != null)
            {
                return cached.HasValue ? cached.Value : null;
            }
        }

        // Degraded mode: do not fail the request because the lock owner is slow or the cache is gone.
        return await factory();
    }

    /// <summary>
    /// Versioned variant of <see cref="GetOrCreateAsync{T}"/>: reads the current version of the
    /// cache group and lets <paramref name="keyFactory"/> build the concrete key with it.
    /// After a mutation increments the version, the old keys are no longer looked up.
    /// </summary>
    /// <typeparam name="T">The value type.</typeparam>
    /// <param name="cache">The cache service.</param>
    /// <param name="versionKey">The version counter of the cache group.</param>
    /// <param name="keyFactory">Builds the cache key from the current version.</param>
    /// <param name="timeToLive">The time to live for non-null values.</param>
    /// <param name="nullValueTimeToLive">The time to live for cached <c>null</c> values.</param>
    /// <param name="factory">The factory that loads the value from the source of truth.</param>
    /// <param name="options">The cache options; defaults are used when <c>null</c>.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The cached or loaded value.</returns>
    public static async Task<T?> GetOrCreateVersionedAsync<T>(
        this ICacheService cache,
        string versionKey,
        Func<long, string> keyFactory,
        TimeSpan timeToLive,
        TimeSpan nullValueTimeToLive,
        Func<Task<T?>> factory,
        CacheOptions? options = null,
        CancellationToken cancellationToken = default)
        where T : class
    {
        var version = await cache.GetVersionAsync(versionKey, cancellationToken);

        return await cache.GetOrCreateAsync(keyFactory(version), timeToLive, nullValueTimeToLive, factory, options, cancellationToken);
    }
}
