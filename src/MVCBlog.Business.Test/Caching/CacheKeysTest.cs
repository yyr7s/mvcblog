using MVCBlog.Business.Caching;
using Xunit;

namespace MVCBlog.Business.Test.Caching;

public class CacheKeysTest
{
    [Fact]
    public void BlogList_IncludesVersionPagingAndTag()
    {
        Assert.Equal("blog:list:v3:s10:t20:tag=dotnet", CacheKeys.BlogList(3, 10, 20, "dotnet"));
    }

    [Fact]
    public void BlogList_WithoutTag_UsesPlaceholder()
    {
        Assert.Equal("blog:list:v0:s0:t5:tag=-", CacheKeys.BlogList(0, 0, 5, null));
    }

    [Fact]
    public void BlogList_DifferentFilters_ProduceDifferentKeys()
    {
        Assert.NotEqual(CacheKeys.BlogList(1, 0, 5, "a"), CacheKeys.BlogList(1, 0, 5, "b"));
        Assert.NotEqual(CacheKeys.BlogList(1, 0, 5, "a"), CacheKeys.BlogList(1, 5, 5, "a"));
        Assert.NotEqual(CacheKeys.BlogList(1, 0, 5, "a"), CacheKeys.BlogList(2, 0, 5, "a"));
    }

    [Fact]
    public void BlogEntry_IncludesVersionAndPermalink()
    {
        Assert.Equal("blog:entry:v7:my-post", CacheKeys.BlogEntry(7, "my-post"));
        Assert.NotEqual(CacheKeys.BlogEntry(1, "post"), CacheKeys.BlogEntry(2, "post"));
    }

    [Fact]
    public void Lock_DerivesFromCacheKey()
    {
        Assert.Equal("lock:blog:entry:v1:post", CacheKeys.Lock("blog:entry:v1:post"));
    }
}
