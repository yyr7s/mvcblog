using MVCBlog.Business.Caching;
using StackExchange.Redis;

namespace MVCBlog.Web.Infrastructure.Caching;

/// <summary>
/// Wraps the Redis cache and turns Redis failures into cache misses / no-ops.
/// The blog must stay available (served from SQL Server) even when Redis is down.
/// </summary>
public sealed class ResilientCacheService : ICacheService
{
    private readonly ICacheService inner;

    private readonly ILogger<ResilientCacheService> logger;

    /// <summary>
    /// Initializes a new instance of the <see cref="ResilientCacheService"/> class.
    /// </summary>
    /// <param name="inner">The decorated cache service.</param>
    /// <param name="logger">The logger.</param>
    public ResilientCacheService(ICacheService inner, ILogger<ResilientCacheService> logger)
    {
        this.inner = inner;
        this.logger = logger;
    }

    /// <inheritdoc />
    public bool IsAvailable
    {
        get
        {
            try
            {
                return this.inner.IsAvailable;
            }
            catch (Exception exception) when (IsCacheFailure(exception))
            {
                return false;
            }
        }
    }

    /// <inheritdoc />
    public async Task<T?> GetAsync<T>(string key, CancellationToken cancellationToken = default)
    {
        if (!this.IsAvailable)
        {
            return default;
        }

        try
        {
            return await this.inner.GetAsync<T>(key, cancellationToken);
        }
        catch (Exception exception) when (IsCacheFailure(exception))
        {
            this.LogFailure(exception, nameof(this.GetAsync));
            return default;
        }
    }

    /// <inheritdoc />
    public async Task SetAsync<T>(string key, T value, TimeSpan timeToLive, CancellationToken cancellationToken = default)
    {
        if (!this.IsAvailable)
        {
            return;
        }

        try
        {
            await this.inner.SetAsync(key, value, timeToLive, cancellationToken);
        }
        catch (Exception exception) when (IsCacheFailure(exception))
        {
            this.LogFailure(exception, nameof(this.SetAsync));
        }
    }

    /// <inheritdoc />
    public async Task RemoveAsync(string key, CancellationToken cancellationToken = default)
    {
        if (!this.IsAvailable)
        {
            return;
        }

        try
        {
            await this.inner.RemoveAsync(key, cancellationToken);
        }
        catch (Exception exception) when (IsCacheFailure(exception))
        {
            this.LogFailure(exception, nameof(this.RemoveAsync));
        }
    }

    /// <inheritdoc />
    public async Task<long> GetVersionAsync(string versionKey, CancellationToken cancellationToken = default)
    {
        if (!this.IsAvailable)
        {
            return 0;
        }

        try
        {
            return await this.inner.GetVersionAsync(versionKey, cancellationToken);
        }
        catch (Exception exception) when (IsCacheFailure(exception))
        {
            this.LogFailure(exception, nameof(this.GetVersionAsync));
            return 0;
        }
    }

    /// <inheritdoc />
    public async Task<long> IncrementVersionAsync(string versionKey, CancellationToken cancellationToken = default)
    {
        if (!this.IsAvailable)
        {
            return 0;
        }

        try
        {
            return await this.inner.IncrementVersionAsync(versionKey, cancellationToken);
        }
        catch (Exception exception) when (IsCacheFailure(exception))
        {
            this.LogFailure(exception, nameof(this.IncrementVersionAsync));
            return 0;
        }
    }

    /// <inheritdoc />
    public async Task<string?> TryAcquireLockAsync(string lockKey, TimeSpan lockTimeout, CancellationToken cancellationToken = default)
    {
        if (!this.IsAvailable)
        {
            return null;
        }

        try
        {
            return await this.inner.TryAcquireLockAsync(lockKey, lockTimeout, cancellationToken);
        }
        catch (Exception exception) when (IsCacheFailure(exception))
        {
            this.LogFailure(exception, nameof(this.TryAcquireLockAsync));
            return null;
        }
    }

    /// <inheritdoc />
    public async Task ReleaseLockAsync(string lockKey, string lockToken, CancellationToken cancellationToken = default)
    {
        if (!this.IsAvailable)
        {
            return;
        }

        try
        {
            await this.inner.ReleaseLockAsync(lockKey, lockToken, cancellationToken);
        }
        catch (Exception exception) when (IsCacheFailure(exception))
        {
            this.LogFailure(exception, nameof(this.ReleaseLockAsync));
        }
    }

    private static bool IsCacheFailure(Exception exception)
    {
        return exception is RedisException or TimeoutException;
    }

    private void LogFailure(Exception exception, string operation)
    {
        this.logger.LogWarning(exception, "Redis operation {Operation} failed; continuing without cache", operation);
    }
}
