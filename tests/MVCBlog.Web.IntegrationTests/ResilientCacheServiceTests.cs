#pragma warning disable xUnit1051 // Test cancellation is not critical for these integration tests

using Microsoft.Extensions.Logging.Abstractions;
using MVCBlog.Business.Caching;
using MVCBlog.Web.Infrastructure.Caching;
using StackExchange.Redis;
using Xunit;

namespace MVCBlog.Web.IntegrationTests;

/// <summary>
/// Verifies that Redis failures degrade to cache misses / no-ops instead of failing requests.
/// No container is needed: the inner cache service simulates a Redis outage.
/// </summary>
public sealed class ResilientCacheServiceTests
{
    private readonly ResilientCacheService sut;

    public ResilientCacheServiceTests()
    {
        this.sut = new ResilientCacheService(new FailingCacheService(), NullLogger<ResilientCacheService>.Instance);
    }

    [Fact]
    public void IsAvailable_WhenInnerThrows_ReturnsFalse()
    {
        var sut = new ResilientCacheService(new FailingIsAvailableCacheService(), NullLogger<ResilientCacheService>.Instance);

        Assert.False(sut.IsAvailable);
    }

    [Fact]
    public async Task GetAsync_WhenRedisThrows_ReturnsNull()
    {
        Assert.Null(await this.sut.GetAsync<string>("key"));
    }

    [Fact]
    public async Task SetAsync_WhenRedisThrows_DoesNotThrow()
    {
        await this.sut.SetAsync("key", "value", TimeSpan.FromMinutes(1));
    }

    [Fact]
    public async Task RemoveAsync_WhenRedisThrows_DoesNotThrow()
    {
        await this.sut.RemoveAsync("key");
    }

    [Fact]
    public async Task GetVersionAsync_WhenRedisThrows_ReturnsZero()
    {
        Assert.Equal(0, await this.sut.GetVersionAsync("version"));
    }

    [Fact]
    public async Task IncrementVersionAsync_WhenRedisThrows_ReturnsZero()
    {
        Assert.Equal(0, await this.sut.IncrementVersionAsync("version"));
    }

    [Fact]
    public async Task TryAcquireLockAsync_WhenRedisThrows_ReturnsNull()
    {
        Assert.Null(await this.sut.TryAcquireLockAsync("lock", TimeSpan.FromSeconds(1)));
    }

    [Fact]
    public async Task ReleaseLockAsync_WhenRedisThrows_DoesNotThrow()
    {
        await this.sut.ReleaseLockAsync("lock", "token");
    }

    [Fact]
    public async Task CacheAside_WhenRedisIsDown_LoadsDirectlyFromFactory()
    {
        var calls = 0;
        Task<string?> Factory()
        {
            calls++;
            return Task.FromResult<string?>("from-database");
        }

        var first = await this.sut.GetOrCreateAsync("key", TimeSpan.FromMinutes(1), TimeSpan.FromSeconds(30), Factory);
        var second = await this.sut.GetOrCreateAsync("key", TimeSpan.FromMinutes(1), TimeSpan.FromSeconds(30), Factory);

        Assert.Equal("from-database", first);
        Assert.Equal("from-database", second);
        Assert.Equal(2, calls);
    }

    /// <summary>Simulates Redis that reports itself connected but fails on every command.</summary>
    private sealed class FailingCacheService : ICacheService
    {
        public bool IsAvailable => true;

        public Task<T?> GetAsync<T>(string key, CancellationToken cancellationToken = default)
        {
            throw new RedisException("simulated Redis outage");
        }

        public Task SetAsync<T>(string key, T value, TimeSpan timeToLive, CancellationToken cancellationToken = default)
        {
            throw new RedisException("simulated Redis outage");
        }

        public Task RemoveAsync(string key, CancellationToken cancellationToken = default)
        {
            throw new RedisException("simulated Redis outage");
        }

        public Task<long> GetVersionAsync(string versionKey, CancellationToken cancellationToken = default)
        {
            throw new RedisException("simulated Redis outage");
        }

        public Task<long> IncrementVersionAsync(string versionKey, CancellationToken cancellationToken = default)
        {
            throw new RedisException("simulated Redis outage");
        }

        public Task<string?> TryAcquireLockAsync(string lockKey, TimeSpan lockTimeout, CancellationToken cancellationToken = default)
        {
            throw new RedisException("simulated Redis outage");
        }

        public Task ReleaseLockAsync(string lockKey, string lockToken, CancellationToken cancellationToken = default)
        {
            throw new RedisException("simulated Redis outage");
        }
    }

    /// <summary>Simulates a cache backend whose availability probe itself fails.</summary>
    private sealed class FailingIsAvailableCacheService : ICacheService
    {
        public bool IsAvailable => throw new RedisException("simulated Redis outage");

        public Task<T?> GetAsync<T>(string key, CancellationToken cancellationToken = default)
        {
            throw new NotSupportedException();
        }

        public Task SetAsync<T>(string key, T value, TimeSpan timeToLive, CancellationToken cancellationToken = default)
        {
            throw new NotSupportedException();
        }

        public Task RemoveAsync(string key, CancellationToken cancellationToken = default)
        {
            throw new NotSupportedException();
        }

        public Task<long> GetVersionAsync(string versionKey, CancellationToken cancellationToken = default)
        {
            throw new NotSupportedException();
        }

        public Task<long> IncrementVersionAsync(string versionKey, CancellationToken cancellationToken = default)
        {
            throw new NotSupportedException();
        }

        public Task<string?> TryAcquireLockAsync(string lockKey, TimeSpan lockTimeout, CancellationToken cancellationToken = default)
        {
            throw new NotSupportedException();
        }

        public Task ReleaseLockAsync(string lockKey, string lockToken, CancellationToken cancellationToken = default)
        {
            throw new NotSupportedException();
        }
    }
}
