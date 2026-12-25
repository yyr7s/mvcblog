#pragma warning disable xUnit1051 // Test cancellation is not critical for these fast unit tests

using System;
using System.Threading.Tasks;
using Microsoft.Extensions.Caching.Memory;
using MVCBlog.Business.Caching;
using Xunit;

namespace MVCBlog.Business.Test.Caching;

public class InMemoryCacheServiceTest
{
    private readonly InMemoryCacheService sut;

    public InMemoryCacheServiceTest()
    {
        this.sut = new InMemoryCacheService(new MemoryCache(new MemoryCacheOptions()));
    }

    [Fact]
    public void IsAvailable()
    {
        Assert.True(this.sut.IsAvailable);
    }

    [Fact]
    public async Task SetAndGet_RoundTrip()
    {
        var value = new TestValue { Name = "hello", Count = 2 };

        await this.sut.SetAsync("key", value, TimeSpan.FromMinutes(1));

        var cached = await this.sut.GetAsync<TestValue>("key");
        Assert.NotNull(cached);
        Assert.Equal("hello", cached!.Name);
        Assert.Equal(2, cached.Count);
    }

    [Fact]
    public async Task Get_HitReturnsIndependentObjectGraph()
    {
        await this.sut.SetAsync("key", new TestValue { Name = "original" }, TimeSpan.FromMinutes(1));

        var first = await this.sut.GetAsync<TestValue>("key");
        first!.Name = "changed";
        var second = await this.sut.GetAsync<TestValue>("key");

        Assert.Equal("original", second!.Name);
    }

    [Fact]
    public async Task Get_MissingKey_ReturnsNull()
    {
        Assert.Null(await this.sut.GetAsync<TestValue>("missing"));
    }

    [Fact]
    public async Task SetExpiredValue_IsNotReturned()
    {
        await this.sut.SetAsync("key", new TestValue { Name = "v" }, TimeSpan.FromMilliseconds(30));

        await Task.Delay(120);

        Assert.Null(await this.sut.GetAsync<TestValue>("key"));
    }

    [Fact]
    public async Task Remove_DeletesValue()
    {
        await this.sut.SetAsync("key", new TestValue { Name = "v" }, TimeSpan.FromMinutes(1));

        await this.sut.RemoveAsync("key");

        Assert.Null(await this.sut.GetAsync<TestValue>("key"));
    }

    [Fact]
    public async Task Version_StartsAtZeroAndIncrements()
    {
        Assert.Equal(0, await this.sut.GetVersionAsync("v"));

        Assert.Equal(1, await this.sut.IncrementVersionAsync("v"));
        Assert.Equal(2, await this.sut.IncrementVersionAsync("v"));
        Assert.Equal(2, await this.sut.GetVersionAsync("v"));
    }

    [Fact]
    public async Task Lock_CannotBeAcquiredTwice()
    {
        var token = await this.sut.TryAcquireLockAsync("lock", TimeSpan.FromSeconds(5));

        Assert.NotNull(token);
        Assert.Null(await this.sut.TryAcquireLockAsync("lock", TimeSpan.FromSeconds(5)));
    }

    [Fact]
    public async Task Lock_ReleasedByOwner_CanBeAcquiredAgain()
    {
        var token = await this.sut.TryAcquireLockAsync("lock", TimeSpan.FromSeconds(5));

        await this.sut.ReleaseLockAsync("lock", token!);

        Assert.NotNull(await this.sut.TryAcquireLockAsync("lock", TimeSpan.FromSeconds(5)));
    }

    [Fact]
    public async Task Lock_CannotBeReleasedByOtherOwner()
    {
        var token = await this.sut.TryAcquireLockAsync("lock", TimeSpan.FromSeconds(5));

        await this.sut.ReleaseLockAsync("lock", "someone-else");

        Assert.Null(await this.sut.TryAcquireLockAsync("lock", TimeSpan.FromSeconds(5)));
        Assert.NotNull(token);
    }

    [Fact]
    public async Task Lock_ExpiresAfterTimeout()
    {
        Assert.NotNull(await this.sut.TryAcquireLockAsync("lock", TimeSpan.FromMilliseconds(30)));

        await Task.Delay(120);

        Assert.NotNull(await this.sut.TryAcquireLockAsync("lock", TimeSpan.FromSeconds(5)));
    }

    private sealed class TestValue
    {
        public string Name { get; set; } = string.Empty;

        public int Count { get; set; }
    }
}
