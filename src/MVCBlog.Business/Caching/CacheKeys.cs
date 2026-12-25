using System.Globalization;

namespace MVCBlog.Business.Caching;

/// <summary>
/// Cache key conventions.
/// Blog data is cached in two versioned groups (list pages and entry detail pages).
/// Every key embeds the current group version; invalidating a group only increments its
/// version counter, so all old keys become unreachable without scanning or deleting them.
/// </summary>
public static class CacheKeys
{
    /// <summary>
    /// The version counter of the blog entry list group (index, tag pages).
    /// </summary>
    public const string BlogListVersion = "blog:list:version";

    /// <summary>
    /// The version counter of the blog entry detail group.
    /// </summary>
    public const string BlogEntryVersion = "blog:entry:version";

    /// <summary>
    /// Builds the key of a blog entry list page.
    /// Search results are deliberately not cached, therefore no search term is part of the key.
    /// </summary>
    /// <param name="version">The current version of the list group.</param>
    /// <param name="skip">The number of skipped entries.</param>
    /// <param name="top">The number of requested entries.</param>
    /// <param name="tag">The optional tag filter.</param>
    /// <returns>The cache key.</returns>
    public static string BlogList(long version, int skip, int top, string? tag)
    {
        return string.Create(
            CultureInfo.InvariantCulture,
            $"blog:list:v{version}:s{skip}:t{top}:tag={tag ?? "-"}");
    }

    /// <summary>
    /// Builds the key of a blog entry detail page.
    /// </summary>
    /// <param name="version">The current version of the entry group.</param>
    /// <param name="permalink">The permalink of the entry.</param>
    /// <returns>The cache key.</returns>
    public static string BlogEntry(long version, string permalink)
    {
        return $"blog:entry:v{version}:{permalink}";
    }

    /// <summary>
    /// Builds the key of the rebuild lock belonging to a cache key.
    /// </summary>
    /// <param name="cacheKey">The cache key.</param>
    /// <returns>The lock key.</returns>
    public static string Lock(string cacheKey)
    {
        return $"lock:{cacheKey}";
    }
}
