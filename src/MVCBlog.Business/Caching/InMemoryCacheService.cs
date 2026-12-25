using System.Collections.Concurrent;
using Microsoft.Extensions.Caching.Memory;

namespace MVCBlog.Business.Caching;

/// <summary>
/// Process-local cache implementation used when no Redis is configured
/// (development, unit tests). It mirrors the Redis semantics: absolute TTL,
/// version counters, and expiring locks.
/// </summary>
public sealed class InMemoryCacheService : ICacheService
{
    private readonly IMemoryCache memoryCache;

    private readonly ConcurrentDictionary<string, long> versions = new(StringComparer.Ordinal);

    private readonly ConcurrentDictionary<string, LockEntry> locks = new(StringComparer.Ordinal);

    /// <summary>
    /// Initializes a new instance of the <see cref="InMemoryCacheService"/> class.
    /// </summary>
    /// <param name="memoryCache">The underlying memory cache.</param>
    public InMemoryCacheService(IMemoryCache memoryCache)
    {
        this.memoryCache = memoryCache;
    }

    /// <inheritdoc />
    public bool IsAvailable => true;

    /// <inheritdoc />
    public Task<T?> GetAsync<T>(string key, CancellationToken cancellationToken = default)
    {
        // Values are stored as JSON payloads so that a hit returns a fresh object graph,
        // exactly like the Redis implementation (no shared mutable instances).
        if (!this.memoryCache.TryGetValue(key, out string? payload) || payload == null)
        {
            return Task.FromResult<T?>(default);
        }

        return Task.FromResult(CacheSerializer.TryDeserialize<T>(payload, out var value) ? value : default);
    }

    /// <inheritdoc />
    public Task SetAsync<T>(string key, T value, TimeSpan timeToLive, CancellationToken cancellationToken = default)
    {
        var payload = CacheSerializer.TrySerialize(value);
        if (payload != null)
        {
            this.memoryCache.Set(key, payload, new MemoryCacheEntryOptions { AbsoluteExpirationRelativeToNow = timeToLive });
        }

        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public Task RemoveAsync(string key, CancellationToken cancellationToken = default)
    {
        this.memoryCache.Remove(key);
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public Task<long> GetVersionAsync(string versionKey, CancellationToken cancellationToken = default)
    {
        return Task.FromResult(this.versions.GetValueOrDefault(versionKey));
    }

    /// <inheritdoc />
    public Task<long> IncrementVersionAsync(string versionKey, CancellationToken cancellationToken = default)
    {
        return Task.FromResult(this.versions.AddOrUpdate(versionKey, 1, (_, current) => current + 1));
    }

    /// <inheritdoc />
    public Task<string?> TryAcquireLockAsync(string lockKey, TimeSpan lockTimeout, CancellationToken cancellationToken = default)
    {
        var now = DateTimeOffset.UtcNow;
        var token = Guid.NewGuid().ToString("N");

        while (true)
        {
            if (this.locks.TryAdd(lockKey, new LockEntry(token, now + lockTimeout)))
            {
                return Task.FromResult<string?>(token);
            }

            if (!this.locks.TryGetValue(lockKey, out var existing))
            {
                continue;
            }

            if (existing.ExpiresAt > now)
            {
                return Task.FromResult<string?>(null);
            }

            // Take over an expired lock (compare-and-swap on the exact expired entry).
            if (this.locks.TryUpdate(lockKey, new LockEntry(token, now + lockTimeout), existing))
            {
                return Task.FromResult<string?>(token);
            }
        }
    }

    /// <inheritdoc />
    public Task ReleaseLockAsync(string lockKey, string lockToken, CancellationToken cancellationToken = default)
    {
        // Only the owner may release: compare-and-delete.
        if (this.locks.TryGetValue(lockKey, out var existing) && existing.Token == lockToken)
        {
            this.locks.TryRemove(new KeyValuePair<string, LockEntry>(lockKey, existing));
        }

        return Task.CompletedTask;
    }

    private sealed record LockEntry(string Token, DateTimeOffset ExpiresAt);
}
