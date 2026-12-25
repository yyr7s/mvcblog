#pragma warning disable xUnit1051 // Test cancellation is not critical for these integration tests

using Microsoft.Extensions.Logging.Abstractions;
using MVCBlog.Business.Caching;
using MVCBlog.Web.Infrastructure.Caching;
using MVCBlog.Web.IntegrationTests.Fixtures;
using StackExchange.Redis;
using Xunit;

namespace MVCBlog.Web.IntegrationTests;

/// <summary>
/// Exercises RedisCacheService against a real Redis started by Testcontainers:
/// JSON serialization, absolute TTL, version counters and SET NX / Lua lock semantics.
/// </summary>
[Collection(RedisCollection.Name)]
public sealed class RedisCacheServiceTests : IAsyncLifetime
{
    private const string KeyPrefix = "it:";

    private readonly RedisContainerFixture fixture;

    private readonly RedisCacheService sut;

    public RedisCacheServiceTests(RedisContainerFixture fixture)
    {
        this.fixture = fixture;
        this.sut = new RedisCacheService(fixture.Connection, NullLogger<RedisCacheService>.Instance);
    }

    private IDatabase Database => this.fixture.Connection.GetDatabase();

    public async ValueTask InitializeAsync()
    {
        // Isolate this test: the fixture's Redis is shared by the whole collection.
        await this.Database.ExecuteAsync("FLUSHDB");
    }

    public ValueTask DisposeAsync()
    {
        return ValueTask.CompletedTask;
    }

    [Fact]
    public async Task IsAvailable()
    {
        Assert.True(this.sut.IsAvailable);
    }

    [Fact]
    public async Task SetAndGet_RoundTripsObjectGraph()
    {
        var value = new TestEntity
        {
            Name = "entry",
            Count = 42,
            Tags = ["dotnet", "redis"],
            Details = new TestDetails { Author = "tester" }
        };

        await this.sut.SetAsync(KeyPrefix + "entry", value, TimeSpan.FromMinutes(1));

        var cached = await this.sut.GetAsync<TestEntity>(KeyPrefix + "entry");

        Assert.NotNull(cached);
        Assert.Equal("entry", cached.Name);
        Assert.Equal(42, cached.Count);
        Assert.Equal(["dotnet", "redis"], cached.Tags);
        Assert.Equal("tester", cached.Details?.Author);
    }

    [Fact]
    public async Task Get_MissingKey_ReturnsNull()
    {
        Assert.Null(await this.sut.GetAsync<TestEntity>(KeyPrefix + "missing"));
    }

    [Fact]
    public async Task Get_CorruptedPayload_IsTreatedAsMiss()
    {
        await this.Database.StringSetAsync(KeyPrefix + "broken", "{ not valid json");

        Assert.Null(await this.sut.GetAsync<TestEntity>(KeyPrefix + "broken"));
    }

    [Fact]
    public async Task Set_AppliesAbsoluteTimeToLive()
    {
        await this.sut.SetAsync(KeyPrefix + "ttl", new TestEntity { Name = "ttl" }, TimeSpan.FromMinutes(1));

        var ttl = await this.Database.KeyTimeToLiveAsync(KeyPrefix + "ttl");

        Assert.NotNull(ttl);
        Assert.InRange(ttl.Value, TimeSpan.FromSeconds(1), TimeSpan.FromMinutes(1));
    }

    [Fact]
    public async Task ExpiredEntry_IsNoLongerReturned()
    {
        await this.sut.SetAsync(KeyPrefix + "short", new TestEntity { Name = "short" }, TimeSpan.FromMilliseconds(100));

        await Task.Delay(400);

        Assert.Null(await this.sut.GetAsync<TestEntity>(KeyPrefix + "short"));
    }

    [Fact]
    public async Task Remove_DeletesKey()
    {
        await this.sut.SetAsync(KeyPrefix + "remove", new TestEntity { Name = "remove" }, TimeSpan.FromMinutes(1));

        await this.sut.RemoveAsync(KeyPrefix + "remove");

        Assert.Null(await this.sut.GetAsync<TestEntity>(KeyPrefix + "remove"));
        Assert.False(await this.Database.KeyExistsAsync(KeyPrefix + "remove"));
    }

    [Fact]
    public async Task Version_StartsAtZeroAndIsIncrementedAtomically()
    {
        Assert.Equal(0, await this.sut.GetVersionAsync(KeyPrefix + "version"));

        Assert.Equal(1, await this.sut.IncrementVersionAsync(KeyPrefix + "version"));
        Assert.Equal(2, await this.sut.IncrementVersionAsync(KeyPrefix + "version"));
        Assert.Equal(2, await this.sut.GetVersionAsync(KeyPrefix + "version"));
    }

    [Fact]
    public async Task Lock_CanOnlyBeAcquiredOnce()
    {
        var token = await this.sut.TryAcquireLockAsync(KeyPrefix + "lock", TimeSpan.FromSeconds(5));

        Assert.NotNull(token);
        Assert.Null(await this.sut.TryAcquireLockAsync(KeyPrefix + "lock", TimeSpan.FromSeconds(5)));
    }

    [Fact]
    public async Task Lock_ReleaseByNonOwner_KeepsLock()
    {
        var token = await this.sut.TryAcquireLockAsync(KeyPrefix + "lock", TimeSpan.FromSeconds(5));

        await this.sut.ReleaseLockAsync(KeyPrefix + "lock", "not-the-owner");

        Assert.NotNull(token);
        Assert.Null(await this.sut.TryAcquireLockAsync(KeyPrefix + "lock", TimeSpan.FromSeconds(5)));
    }

    [Fact]
    public async Task Lock_ReleasedByOwner_CanBeAcquiredAgain()
    {
        var token = await this.sut.TryAcquireLockAsync(KeyPrefix + "lock", TimeSpan.FromSeconds(5));
        Assert.NotNull(token);

        await this.sut.ReleaseLockAsync(KeyPrefix + "lock", token);

        Assert.NotNull(await this.sut.TryAcquireLockAsync(KeyPrefix + "lock", TimeSpan.FromSeconds(5)));
    }

    [Fact]
    public async Task Lock_ExpiresAfterTimeout()
    {
        Assert.NotNull(await this.sut.TryAcquireLockAsync(KeyPrefix + "lock", TimeSpan.FromMilliseconds(100)));

        await Task.Delay(500);

        Assert.NotNull(await this.sut.TryAcquireLockAsync(KeyPrefix + "lock", TimeSpan.FromSeconds(5)));
    }

    [Fact]
    public async Task TwoInstances_ShareCacheAndInvalidationState()
    {
        // Two service instances over the same Redis simulate two application instances.
        var otherInstance = new RedisCacheService(this.fixture.Connection, NullLogger<RedisCacheService>.Instance);

        await this.sut.SetAsync(KeyPrefix + "shared", new TestEntity { Name = "from-first" }, TimeSpan.FromMinutes(1));
        var read = await otherInstance.GetAsync<TestEntity>(KeyPrefix + "shared");
        Assert.Equal("from-first", read?.Name);

        await this.sut.IncrementVersionAsync(KeyPrefix + "shared-version");
        Assert.Equal(1, await otherInstance.GetVersionAsync(KeyPrefix + "shared-version"));
    }

    [Fact]
    public async Task CacheAside_OverRedis_CachesNullValues()
    {
        var options = new CacheOptions
        {
            LockTimeout = TimeSpan.FromSeconds(5),
            LockWaitTimeout = TimeSpan.FromMilliseconds(500),
            LockPollInterval = TimeSpan.FromMilliseconds(20)
        };
        var calls = 0;
        Task<TestEntity?> Factory()
        {
            calls++;
            return Task.FromResult<TestEntity?>(null);
        }

        var key = KeyPrefix + "negative";

        Assert.Null(await this.sut.GetOrCreateAsync(key, TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(1), Factory, options));
        Assert.Null(await this.sut.GetOrCreateAsync(key, TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(1), Factory, options));

        Assert.Equal(1, calls);
        var raw = await this.Database.StringGetAsync(key);
        Assert.Contains("\"hasValue\":false", raw.ToString());
    }

    [Fact]
    public async Task CacheAside_OverRedis_ConcurrentCallersRebuildOnce()
    {
        var options = new CacheOptions
        {
            LockTimeout = TimeSpan.FromSeconds(5),
            LockWaitTimeout = TimeSpan.FromSeconds(5),
            LockPollInterval = TimeSpan.FromMilliseconds(20)
        };
        var factoryStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseFactory = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = 0;

        async Task<TestEntity?> Factory()
        {
            Interlocked.Increment(ref calls);
            factoryStarted.TrySetResult();
            await releaseFactory.Task;
            return new TestEntity { Name = "rebuilt-once" };
        }

        var key = KeyPrefix + "concurrent";
        var first = this.sut.GetOrCreateAsync(key, TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(1), Factory, options);
        await factoryStarted.Task;
        var waiting = this.sut.GetOrCreateAsync(key, TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(1), Factory, options);
        await Task.Delay(150);
        releaseFactory.SetResult();

        var results = await Task.WhenAll(first, waiting);

        Assert.Equal(1, calls);
        Assert.Equal("rebuilt-once", results[0]?.Name);
        Assert.Equal("rebuilt-once", results[1]?.Name);
    }

    [Fact]
    public async Task CacheAside_OverRedis_VersionIncrementRebuilds()
    {
        const string versionKey = KeyPrefix + "list-version";
        var calls = 0;
        Task<TestEntity?> Factory()
        {
            calls++;
            return Task.FromResult<TestEntity?>(new TestEntity { Name = "generation-" + calls });
        }

        var first = await this.sut.GetOrCreateVersionedAsync(
            versionKey,
            version => KeyPrefix + "list:" + version,
            TimeSpan.FromMinutes(1),
            TimeSpan.FromMinutes(1),
            Factory);
        var second = await this.sut.GetOrCreateVersionedAsync(
            versionKey,
            version => KeyPrefix + "list:" + version,
            TimeSpan.FromMinutes(1),
            TimeSpan.FromMinutes(1),
            Factory);
        Assert.Equal("generation-1", first?.Name);
        Assert.Equal("generation-1", second?.Name);

        await this.sut.IncrementVersionAsync(versionKey);

        var third = await this.sut.GetOrCreateVersionedAsync(
            versionKey,
            version => KeyPrefix + "list:" + version,
            TimeSpan.FromMinutes(1),
            TimeSpan.FromMinutes(1),
            Factory);

        Assert.Equal("generation-2", third?.Name);
        Assert.Equal(2, calls);
    }

    public sealed class TestEntity
    {
        public string Name { get; set; } = string.Empty;

        public int Count { get; set; }

        public List<string> Tags { get; set; } = [];

        public TestDetails? Details { get; set; }
    }

    public sealed class TestDetails
    {
        public string Author { get; set; } = string.Empty;
    }
}
