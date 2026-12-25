using MVCBlog.Business.Caching;
using StackExchange.Redis;

namespace MVCBlog.Web.Infrastructure.Caching;

/// <summary>
/// Registers the blog cache: Redis when <c>ConnectionStrings:Redis</c> is configured,
/// otherwise a process-local in-memory cache.
/// </summary>
public static class CachingServiceCollectionExtensions
{
    /// <summary>
    /// Adds the cache services used by the blog.
    /// </summary>
    /// <param name="services">The service collection.</param>
    /// <param name="configuration">The application configuration.</param>
    /// <returns>The service collection.</returns>
    public static IServiceCollection AddBlogCaching(this IServiceCollection services, IConfiguration configuration)
    {
        services.Configure<CacheOptions>(configuration.GetSection("Caching"));

        var redisConnectionString = configuration.GetConnectionString("Redis");
        if (string.IsNullOrWhiteSpace(redisConnectionString))
        {
            services.AddMemoryCache();
            services.AddSingleton<ICacheService, InMemoryCacheService>();
            return services;
        }

        var options = ConfigurationOptions.Parse(redisConnectionString);

        // The application must start (and keep serving from SQL Server) even when Redis is down.
        options.AbortOnConnectFail = false;

        services.AddSingleton<IConnectionMultiplexer>(_ => ConnectionMultiplexer.Connect(options));
        services.AddSingleton<RedisCacheService>();
        services.AddSingleton<ICacheService>(serviceProvider => new ResilientCacheService(
            serviceProvider.GetRequiredService<RedisCacheService>(),
            serviceProvider.GetRequiredService<ILogger<ResilientCacheService>>()));

        return services;
    }
}
