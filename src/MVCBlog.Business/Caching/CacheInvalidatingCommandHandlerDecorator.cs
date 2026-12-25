namespace MVCBlog.Business.Caching;

/// <summary>
/// Decorates content-changing command handlers and invalidates the blog cache after
/// the write has completed successfully.
/// <para>
/// Invalidation only increments the version counters of the list and entry cache groups:
/// every cached key embeds the version, so all previously cached pages become unreachable
/// at once and expire naturally, without scanning or deleting individual keys.
/// </para>
/// <para>
/// High-frequency counter writes (visits, file downloads) are deliberately not decorated,
/// so they do not invalidate the cache on every request.
/// </para>
/// </summary>
/// <typeparam name="TCommand">The command type.</typeparam>
public sealed class CacheInvalidatingCommandHandlerDecorator<TCommand> : ICommandHandler<TCommand>
{
    private readonly ICommandHandler<TCommand> innerHandler;

    private readonly ICacheService cacheService;

    /// <summary>
    /// Initializes a new instance of the <see cref="CacheInvalidatingCommandHandlerDecorator{TCommand}"/> class.
    /// </summary>
    /// <param name="innerHandler">The decorated command handler.</param>
    /// <param name="cacheService">The cache service.</param>
    public CacheInvalidatingCommandHandlerDecorator(ICommandHandler<TCommand> innerHandler, ICacheService cacheService)
    {
        this.innerHandler = innerHandler;
        this.cacheService = cacheService;
    }

    /// <inheritdoc />
    public async Task HandleAsync(TCommand command)
    {
        await this.innerHandler.HandleAsync(command);

        // Only reached when the handler succeeded: a failed write must not invalidate the cache.
        await this.cacheService.IncrementVersionAsync(CacheKeys.BlogListVersion);
        await this.cacheService.IncrementVersionAsync(CacheKeys.BlogEntryVersion);
    }
}
