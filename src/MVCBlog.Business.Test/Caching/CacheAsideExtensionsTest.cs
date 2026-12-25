#pragma warning disable xUnit1051 // Test cancellation is not critical for these fast unit tests

using System;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Caching.Memory;
using MVCBlog.Business.Caching;
using Xunit;

namespace MVCBlog.Business.Test.Caching;

public class CacheAsideExtensionsTest
{
    private readonly InMemoryCacheService cache;

    private readonly CacheOptions fastTimeoutOptions;

    public CacheAsideExtensionsTest()
    {
        this.cache = new InMemoryCacheService(new MemoryCache(new MemoryCacheOptions()));
        this.fastTimeoutOptions = new CacheOptions
        {
            LockTimeout = TimeSpan.FromSeconds(5),
            LockWaitTimeout = TimeSpan.FromMilliseconds(150),
            LockPollInterval = TimeSpan.FromMilliseconds(10)
        };
    }

    [Fact]
    public async Task Miss_LoadsFromFactoryAndCachesResult()
    {
        var calls = 0;
        Task<TestValue?> Factory()
        {
            calls++;
            return Task.FromResult<TestValue?>(new TestValue { Name = "loaded" });
        }

        var first = await this.cache.GetOrCreateAsync("key", TimeSpan.FromMinutes(1), TimeSpan.FromSeconds(30), Factory);
        var second = await this.cache.GetOrCreateAsync("key", TimeSpan.FromMinutes(1), TimeSpan.FromSeconds(30), Factory);

        Assert.Equal("loaded", first?.Name);
        Assert.Equal("loaded", second?.Name);
        Assert.Equal(1, calls);
    }

    [Fact]
    public async Task NullResult_IsCachedNegatively()
    {
        var calls = 0;
        Task<TestValue?> Factory()
        {
            calls++;
            return Task.FromResult<TestValue?>(null);
        }

        var first = await this.cache.GetOrCreateAsync("key", TimeSpan.FromMinutes(1), TimeSpan.FromSeconds(30), Factory);
        var second = await this.cache.GetOrCreateAsync("key", TimeSpan.FromMinutes(1), TimeSpan.FromSeconds(30), Factory);

        Assert.Null(first);
        Assert.Null(second);
        Assert.Equal(1, calls);
    }

    [Fact]
    public async Task NullResult_ExpiresWithNullTimeToLive()
    {
        var calls = 0;
        Task<TestValue?> Factory()
        {
            calls++;
            return Task.FromResult<TestValue?>(null);
        }

        await this.cache.GetOrCreateAsync("key", TimeSpan.FromMinutes(1), TimeSpan.FromMilliseconds(30), Factory);
        await Task.Delay(120);
        await this.cache.GetOrCreateAsync("key", TimeSpan.FromMinutes(1), TimeSpan.FromMilliseconds(30), Factory);

        Assert.Equal(2, calls);
    }

    [Fact]
    public async Task CachedNullEnvelope_DoesNotCallFactory()
    {
        await this.cache.SetAsync("key", CacheEntry<TestValue>.FromValue(null), TimeSpan.FromMinutes(1));
        var calls = 0;

        var result = await this.cache.GetOrCreateAsync("key", TimeSpan.FromMinutes(1), TimeSpan.FromSeconds(30), () =>
        {
            calls++;
            return Task.FromResult<TestValue?>(new TestValue { Name = "should not load" });
        });

        Assert.Null(result);
        Assert.Equal(0, calls);
    }

    [Fact]
    public async Task ConcurrentRequests_OnlyOneRebuilds()
    {
        var factoryStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseFactory = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = 0;

        async Task<TestValue?> Factory()
        {
            Interlocked.Increment(ref calls);
            factoryStarted.TrySetResult();
            await releaseFactory.Task;
            return new TestValue { Name = "built-once" };
        }

        var first = this.cache.GetOrCreateAsync("key", TimeSpan.FromMinutes(1), TimeSpan.FromSeconds(30), Factory, this.fastTimeoutOptions);
        await factoryStarted.Task;
        var waiting = this.cache.GetOrCreateAsync("key", TimeSpan.FromMinutes(1), TimeSpan.FromSeconds(30), Factory, this.fastTimeoutOptions);

        // Give the second request time to miss the cache, fail to acquire the lock and start polling.
        await Task.Delay(60);
        releaseFactory.SetResult();

        var results = await Task.WhenAll(first, waiting);

        Assert.Equal(1, calls);
        Assert.Equal("built-once", results[0]?.Name);
        Assert.Equal("built-once", results[1]?.Name);
    }

    [Fact]
    public async Task LockWaitTimeout_FallsBackToFactory()
    {
        var lockToken = await this.cache.TryAcquireLockAsync(CacheKeys.Lock("key"), TimeSpan.FromSeconds(5));
        Assert.NotNull(lockToken);
        var calls = 0;

        var result = await this.cache.GetOrCreateAsync(
            "key",
            TimeSpan.FromMinutes(1),
            TimeSpan.FromSeconds(30),
            () =>
            {
                calls++;
                return Task.FromResult<TestValue?>(new TestValue { Name = "fallback" });
            },
            this.fastTimeoutOptions);

        Assert.Equal("fallback", result?.Name);
        Assert.Equal(1, calls);
    }

    [Fact]
    public async Task FactoryThrows_ExceptionPropagatesAndLockIsReleased()
    {
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            this.cache.GetOrCreateAsync<TestValue>(
                "key",
                TimeSpan.FromMinutes(1),
                TimeSpan.FromSeconds(30),
                () => throw new InvalidOperationException("boom")));

        // Nobody owns the lock any more, so a new caller may acquire it.
        var lockToken = await this.cache.TryAcquireLockAsync(CacheKeys.Lock("key"), TimeSpan.FromSeconds(5));
        Assert.NotNull(lockToken);
    }

    [Fact]
    public async Task UnavailableCache_BypassesCacheAndLocks()
    {
        var calls = 0;
        Task<TestValue?> Factory()
        {
            calls++;
            return Task.FromResult<TestValue?>(new TestValue { Name = "direct" });
        }

        var cacheService = new UnavailableCacheService();
        await cacheService.GetOrCreateAsync("key", TimeSpan.FromMinutes(1), TimeSpan.FromSeconds(30), Factory);
        await cacheService.GetOrCreateAsync("key", TimeSpan.FromMinutes(1), TimeSpan.FromSeconds(30), Factory);

        Assert.Equal(2, calls);
        Assert.Equal(0, cacheService.LockAttempts);
    }

    [Fact]
    public async Task GetOrCreateVersioned_NewVersionRebuilds()
    {
        var calls = 0;
        Task<TestValue?> Factory()
        {
            calls++;
            return Task.FromResult<TestValue?>(new TestValue { Name = "v" + calls });
        }

        var first = await this.cache.GetOrCreateVersionedAsync(
            CacheKeys.BlogListVersion,
            version => CacheKeys.BlogList(version, 0, 10, null),
            TimeSpan.FromMinutes(1),
            TimeSpan.FromSeconds(30),
            Factory);
        var second = await this.cache.GetOrCreateVersionedAsync(
            CacheKeys.BlogListVersion,
            version => CacheKeys.BlogList(version, 0, 10, null),
            TimeSpan.FromMinutes(1),
            TimeSpan.FromSeconds(30),
            Factory);

        await this.cache.IncrementVersionAsync(CacheKeys.BlogListVersion);

        var third = await this.cache.GetOrCreateVersionedAsync(
            CacheKeys.BlogListVersion,
            version => CacheKeys.BlogList(version, 0, 10, null),
            TimeSpan.FromMinutes(1),
            TimeSpan.FromSeconds(30),
            Factory);

        Assert.Equal("v1", first?.Name);
        Assert.Equal("v1", second?.Name);
        Assert.Equal("v2", third?.Name);
        Assert.Equal(2, calls);
    }

    private sealed class TestValue
    {
        public string Name { get; set; } = string.Empty;
    }

    private sealed class UnavailableCacheService : ICacheService
    {
        public bool IsAvailable => false;

        public int LockAttempts { get; private set; }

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
            this.LockAttempts++;
            throw new NotSupportedException();
        }

        public Task ReleaseLockAsync(string lockKey, string lockToken, CancellationToken cancellationToken = default)
        {
            throw new NotSupportedException();
        }
    }
}
