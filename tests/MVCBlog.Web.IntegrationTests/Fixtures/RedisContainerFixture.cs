using StackExchange.Redis;
using Testcontainers.Redis;
using Xunit;

namespace MVCBlog.Web.IntegrationTests.Fixtures;

/// <summary>
/// Starts one real Redis container (Testcontainers) for the whole "Redis" test collection
/// and keeps a multiplexer connected to it. The container is stopped and removed when the
/// collection finishes. Each test is responsible for cleaning the data it creates.
/// </summary>
public sealed class RedisContainerFixture : IAsyncLifetime
{
    private readonly RedisContainer container;

    private IConnectionMultiplexer? connection;

    public RedisContainerFixture()
    {
        this.container = new RedisBuilder("redis:7")
            .Build();
    }

    public IConnectionMultiplexer Connection => this.connection
        ?? throw new InvalidOperationException("The Redis container fixture has not been initialized.");

    public async ValueTask InitializeAsync()
    {
        await this.container.StartAsync();

        // allowAdmin is required for the FLUSHDB that isolates every test from the previous one.
        this.connection = await ConnectionMultiplexer.ConnectAsync(this.container.GetConnectionString() + ",allowAdmin=true");
    }

    public async ValueTask DisposeAsync()
    {
        if (this.connection != null)
        {
            await this.connection.DisposeAsync();
        }

        await this.container.DisposeAsync();
    }
}

/// <summary>
/// Shares the Redis container across all test classes of the collection. xUnit executes
/// tests in the same collection sequentially, so FLUSHDB in a test cannot delete the
/// keys of a test that is running in parallel.
/// </summary>
[CollectionDefinition(Name)]
public sealed class RedisCollection : ICollectionFixture<RedisContainerFixture>
{
    public const string Name = "Redis";
}
