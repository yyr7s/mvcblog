#pragma warning disable xUnit1051 // Test cancellation is not critical for these fast unit tests

using System;
using System.Threading.Tasks;
using Microsoft.Extensions.Caching.Memory;
using Moq;
using MVCBlog.Business.Caching;
using Xunit;

namespace MVCBlog.Business.Test.Caching;

public class CacheInvalidatingCommandHandlerDecoratorTest
{
    private readonly Mock<ICommandHandler<TestCommand>> innerHandler;

    private readonly InMemoryCacheService cacheService;

    private readonly CacheInvalidatingCommandHandlerDecorator<TestCommand> sut;

    public CacheInvalidatingCommandHandlerDecoratorTest()
    {
        this.innerHandler = new Mock<ICommandHandler<TestCommand>>();
        this.cacheService = new InMemoryCacheService(new MemoryCache(new MemoryCacheOptions()));
        this.sut = new CacheInvalidatingCommandHandlerDecorator<TestCommand>(this.innerHandler.Object, this.cacheService);
    }

    [Fact]
    public async Task HandleAsync_InnerHandlerCalled()
    {
        var command = new TestCommand();

        await this.sut.HandleAsync(command);

        this.innerHandler.Verify(x => x.HandleAsync(command), Times.Once);
    }

    [Fact]
    public async Task HandleAsync_IncrementsListAndEntryVersions()
    {
        await this.sut.HandleAsync(new TestCommand());

        Assert.Equal(1, await this.cacheService.GetVersionAsync(CacheKeys.BlogListVersion));
        Assert.Equal(1, await this.cacheService.GetVersionAsync(CacheKeys.BlogEntryVersion));
    }

    [Fact]
    public async Task HandleAsync_InnerHandlerThrows_DoesNotInvalidate()
    {
        this.innerHandler.Setup(x => x.HandleAsync(It.IsAny<TestCommand>())).ThrowsAsync(new InvalidOperationException("write failed"));

        await Assert.ThrowsAsync<InvalidOperationException>(() => this.sut.HandleAsync(new TestCommand()));

        Assert.Equal(0, await this.cacheService.GetVersionAsync(CacheKeys.BlogListVersion));
        Assert.Equal(0, await this.cacheService.GetVersionAsync(CacheKeys.BlogEntryVersion));
    }

    public sealed class TestCommand
    {
    }
}
