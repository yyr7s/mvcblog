using System.Globalization;
using System.Text.Json;
using MVCBlog.Business.Caching;
using StackExchange.Redis;

namespace MVCBlog.Web.Infrastructure.Caching;

/// <summary>
/// Redis-backed <see cref="ICacheService"/>.
/// <para>
/// Values are stored as JSON strings with an absolute TTL (Redis SET ... PX / EX).
/// Version counters are plain Redis integers incremented with INCR.
/// Locks are acquired with SET key token NX PX and released with a compare-and-delete Lua script.
/// </para>
/// </summary>
public sealed class RedisCacheService : ICacheService
{
    /// <summary>
    /// Deletes the lock only when it is still owned by the caller (atomic check-and-delete).
    /// </summary>
    private const string ReleaseLockScript =
        "if redis.call('get', KEYS[1]) == ARGV[1] then return redis.call('del', KEYS[1]) else return 0 end";

    private readonly IConnectionMultiplexer connectionMultiplexer;

    private readonly ILogger<RedisCacheService> logger;

    /// <summary>
    /// Initializes a new instance of the <see cref="RedisCacheService"/> class.
    /// </summary>
    /// <param name="connectionMultiplexer">The shared Redis connection.</param>
    /// <param name="logger">The logger.</param>
    public RedisCacheService(IConnectionMultiplexer connectionMultiplexer, ILogger<RedisCacheService> logger)
    {
        this.connectionMultiplexer = connectionMultiplexer;
        this.logger = logger;
    }

    /// <inheritdoc />
    public bool IsAvailable => this.connectionMultiplexer.IsConnected;

    private IDatabase Database => this.connectionMultiplexer.GetDatabase();

    /// <inheritdoc />
    public async Task<T?> GetAsync<T>(string key, CancellationToken cancellationToken = default)
    {
        var value = await this.Database.StringGetAsync(key);
        if (value.IsNullOrEmpty)
        {
            return default;
        }

        try
        {
            if (CacheSerializer.TryDeserialize<T>(value.ToString(), out var deserialized))
            {
                return deserialized;
            }

            // An incompatible or corrupted payload must not break the request: treat it as a cache miss.
            this.logger.LogWarning("Ignoring unreadable cache entry {CacheKey}", key);
            return default;
        }
        catch (Exception exception) when (exception is JsonException or NotSupportedException)
        {
            this.logger.LogWarning(exception, "Ignoring unreadable cache entry {CacheKey}", key);
            return default;
        }
    }

    /// <inheritdoc />
    public Task SetAsync<T>(string key, T value, TimeSpan timeToLive, CancellationToken cancellationToken = default)
    {
        var payload = CacheSerializer.TrySerialize(value);
        if (payload == null)
        {
            // A value that cannot be serialized is simply not cached.
            return Task.CompletedTask;
        }

        return this.Database.StringSetAsync(key, payload, timeToLive);
    }

    /// <inheritdoc />
    public Task RemoveAsync(string key, CancellationToken cancellationToken = default)
    {
        return this.Database.KeyDeleteAsync(key);
    }

    /// <inheritdoc />
    public async Task<long> GetVersionAsync(string versionKey, CancellationToken cancellationToken = default)
    {
        var value = await this.Database.StringGetAsync(versionKey);

        return long.TryParse(value.ToString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var version)
            ? version
            : 0;
    }

    /// <inheritdoc />
    public Task<long> IncrementVersionAsync(string versionKey, CancellationToken cancellationToken = default)
    {
        return this.Database.StringIncrementAsync(versionKey);
    }

    /// <inheritdoc />
    public async Task<string?> TryAcquireLockAsync(string lockKey, TimeSpan lockTimeout, CancellationToken cancellationToken = default)
    {
        var token = Guid.NewGuid().ToString("N");
        var acquired = await this.Database.StringSetAsync(lockKey, token, lockTimeout, When.NotExists);

        return acquired ? token : null;
    }

    /// <inheritdoc />
    public async Task ReleaseLockAsync(string lockKey, string lockToken, CancellationToken cancellationToken = default)
    {
        await this.Database.ScriptEvaluateAsync(ReleaseLockScript, [lockKey], [lockToken]);
    }
}
