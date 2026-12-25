namespace MVCBlog.Business.Caching;

/// <summary>
/// Tunable cache parameters. The defaults are used unless overridden by the
/// <c>Caching</c> configuration section.
/// </summary>
public class CacheOptions
{
    /// <summary>
    /// Gets or sets the time to live of a cached blog entry list page.
    /// </summary>
    public TimeSpan ListTimeToLive { get; set; } = TimeSpan.FromMinutes(2);

    /// <summary>
    /// Gets or sets the time to live of a cached blog entry detail page.
    /// </summary>
    public TimeSpan EntryTimeToLive { get; set; } = TimeSpan.FromMinutes(5);

    /// <summary>
    /// Gets or sets how long a "not found" result (negative cache) is kept.
    /// </summary>
    public TimeSpan NotFoundTimeToLive { get; set; } = TimeSpan.FromSeconds(30);

    /// <summary>
    /// Gets or sets the expiry of a rebuild lock; protects against crashed lock owners.
    /// </summary>
    public TimeSpan LockTimeout { get; set; } = TimeSpan.FromSeconds(5);

    /// <summary>
    /// Gets or sets how long a request waits for another request that is rebuilding the same key.
    /// </summary>
    public TimeSpan LockWaitTimeout { get; set; } = TimeSpan.FromSeconds(2);

    /// <summary>
    /// Gets or sets the interval in which the waiting request polls the cache.
    /// </summary>
    public TimeSpan LockPollInterval { get; set; } = TimeSpan.FromMilliseconds(50);
}
