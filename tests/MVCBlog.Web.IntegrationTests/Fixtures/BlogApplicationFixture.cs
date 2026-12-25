using System.Globalization;
using DotNet.Testcontainers.Builders;
using DotNet.Testcontainers.Containers;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.DependencyInjection;
using MVCBlog.Data;
using StackExchange.Redis;
using Testcontainers.Redis;
using Xunit;

namespace MVCBlog.Web.IntegrationTests.Fixtures;

/// <summary>
/// Starts a real SQL Server container and a real Redis container (both via Testcontainers)
/// and hosts the complete ASP.NET Core application with <see cref="WebApplicationFactory{TEntryPoint}"/>.
/// The application's own startup path runs all EF Core migrations against the empty
/// database, so the tests exercise the same schema as production without a pre-built test database.
/// The containers and the application are shared by every test in the "BlogApplication" collection.
/// </summary>
public sealed class BlogApplicationFixture : IAsyncLifetime
{
    /// <summary>
    /// Login of the user created once after the database was migrated; used to obtain JWTs.
    /// </summary>
    public const string AdminEmail = "api-admin@example.com";

    /// <summary>
    /// Password of the test API user.
    /// </summary>
    public const string AdminPassword = "Passw0rd!123";

    private const string SaPassword = "Blog_Test!Passw0rd";

    private readonly IContainer sqlServer = new ContainerBuilder("mcr.microsoft.com/mssql/server:2022-latest")
        .WithEnvironment("ACCEPT_EULA", "Y")
        .WithEnvironment("MSSQL_SA_PASSWORD", SaPassword)
        .WithPortBinding(1433, assignRandomHostPort: true)
        .WithWaitStrategy(Wait.ForUnixContainer().UntilInternalTcpPortIsAvailable(1433))
        .Build();

    private readonly RedisContainer redis = new RedisBuilder("redis:7").Build();

    private WebApplicationFactory<Program>? factory;

    private HttpClient? client;

    private IConnectionMultiplexer? redisConnection;

    /// <summary>
    /// The HTTP client talking to the in-memory test server.
    /// </summary>
    public HttpClient Client => this.client ?? throw new InvalidOperationException("The application fixture has not been initialized.");

    /// <summary>
    /// The service provider of the running application (used to seed test data).
    /// </summary>
    public IServiceProvider Services => this.factory?.Services ?? throw new InvalidOperationException("The application fixture has not been initialized.");

    /// <summary>
    /// Direct access to the Redis instance of the application, used to inspect cache keys and versions.
    /// </summary>
    public IConnectionMultiplexer Redis => this.redisConnection ?? throw new InvalidOperationException("The application fixture has not been initialized.");

    public async ValueTask InitializeAsync()
    {
        await Task.WhenAll(this.sqlServer.StartAsync(), this.redis.StartAsync());

        string connectionString = string.Create(
            CultureInfo.InvariantCulture,
            $"Server={this.sqlServer.Hostname},{this.sqlServer.GetMappedPublicPort(1433)};Database=MVCBlogIntegrationTests;User Id=sa;Password={SaPassword};TrustServerCertificate=True;MultipleActiveResultSets=true");

        await WaitForSqlServerAsync(connectionString);

        this.factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment("Development");
            builder.UseSetting("ConnectionStrings:EFUnitOfWork", connectionString);
            builder.UseSetting("ConnectionStrings:Redis", this.redis.GetConnectionString());
            builder.UseSetting("Jwt:Key", "integration-test-only-jwt-signing-key-2026-12-25");
            builder.UseSetting("Seq:ServerUrl", string.Empty);
        });

        // Starting the host (first access to the client) also runs Database.MigrateAsync().
        this.client = this.factory.CreateClient();
        this.redisConnection = await ConnectionMultiplexer.ConnectAsync(this.redis.GetConnectionString());
        await this.SeedAdminUserAsync();
    }

    public async ValueTask DisposeAsync()
    {
        if (this.redisConnection != null)
        {
            await this.redisConnection.DisposeAsync();
        }

        this.client?.Dispose();

        if (this.factory != null)
        {
            await this.factory.DisposeAsync();
        }

        await this.redis.DisposeAsync();
        await this.sqlServer.DisposeAsync();
    }

    private async Task SeedAdminUserAsync()
    {
        using IServiceScope scope = this.factory!.Services.CreateScope();
        var userManager = scope.ServiceProvider.GetRequiredService<UserManager<User>>();

        var user = new User
        {
            UserName = AdminEmail,
            Email = AdminEmail,
            EmailConfirmed = true,
            FirstName = "Api",
            LastName = "Admin",
        };

        IdentityResult result = await userManager.CreateAsync(user, AdminPassword);

        if (!result.Succeeded)
        {
            throw new InvalidOperationException(
                "Could not seed the API test user: " + string.Join("; ", result.Errors.Select(e => e.Description)));
        }
    }

    /// <summary>
    /// The container wait strategy only guarantees an open TCP port. SQL Server needs a few
    /// more seconds until the 'sa' login is accepted, so keep trying to connect to master.
    /// </summary>
    private static async Task WaitForSqlServerAsync(string connectionString)
    {
        var builder = new SqlConnectionStringBuilder(connectionString) { InitialCatalog = "master" };
        DateTime deadline = DateTime.UtcNow.AddSeconds(90);
        Exception? lastError = null;

        while (DateTime.UtcNow < deadline)
        {
            try
            {
                await using var connection = new SqlConnection(builder.ConnectionString);
                await connection.OpenAsync();
                return;
            }
            catch (Exception ex) when (ex is SqlException or InvalidOperationException)
            {
                lastError = ex;
                await Task.Delay(500);
            }
        }

        throw new InvalidOperationException("The SQL Server container did not accept connections in time.", lastError);
    }
}

/// <summary>
/// Shares the SQL Server + Redis containers and the hosted application across all app tests.
/// xUnit runs one collection sequentially, so tests do not race for the same database rows.
/// </summary>
[CollectionDefinition(Name)]
public sealed class BlogApplicationCollection : ICollectionFixture<BlogApplicationFixture>
{
    public const string Name = "BlogApplication";
}
