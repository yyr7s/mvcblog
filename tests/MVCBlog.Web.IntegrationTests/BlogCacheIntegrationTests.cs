using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Microsoft.Extensions.DependencyInjection;
using MVCBlog.Business.Caching;
using MVCBlog.Web.IntegrationTests.Fixtures;
using MVCBlog.Web.Models.Api;
using StackExchange.Redis;
using Xunit;

namespace MVCBlog.Web.IntegrationTests;

/// <summary>
/// End-to-end tests of the read cache: anonymous MVC pages must be written to the real Redis
/// instance and API write operations must make the cached pages unreachable through the
/// version counters, without deleting individual keys.
/// </summary>
[Collection(BlogApplicationCollection.Name)]
public sealed class BlogCacheIntegrationTests
{
    private const int IndexPageSize = 10;

    private readonly BlogApplicationFixture fixture;

    public BlogCacheIntegrationTests(BlogApplicationFixture fixture)
    {
        this.fixture = fixture;
    }

    [Fact]
    public async Task AnonymousIndexPage_IsCachedInRedis_AndApiMutationsInvalidateItThroughVersionCounters()
    {
        ICacheService cache = this.fixture.Services.GetRequiredService<ICacheService>();
        IDatabase redis = this.fixture.Redis.GetDatabase();

        long versionBefore = await cache.GetVersionAsync(CacheKeys.BlogListVersion);

        using (HttpResponseMessage indexResponse = await this.fixture.Client.GetAsync("/Blog"))
        {
            Assert.Equal(HttpStatusCode.OK, indexResponse.StatusCode);
        }

        string originalKey = CacheKeys.BlogList(versionBefore, 0, IndexPageSize, null);
        Assert.True(await redis.KeyExistsAsync(originalKey), $"Index page was not cached under '{originalKey}'.");

        TimeSpan? indexTtl = await redis.KeyTimeToLiveAsync(originalKey);
        Assert.NotNull(indexTtl);
        Assert.InRange(indexTtl.Value, TimeSpan.FromSeconds(5), TimeSpan.FromMinutes(2));

        string token = await LoginAsync();
        string marker = ShortId();
        string header = "Cache List " + marker;
        string tag = "cache-tag-" + marker;
        BlogEntryResponse created = await CreatePublishedEntryAsync(token, header, [tag]);

        try
        {
            long versionAfterCreate = await cache.GetVersionAsync(CacheKeys.BlogListVersion);
            Assert.True(versionAfterCreate > versionBefore, "Creating an entry must bump the list cache version.");

            string listKey = CacheKeys.BlogList(versionAfterCreate, 0, IndexPageSize, null);

            using (HttpResponseMessage indexAfterCreate = await this.fixture.Client.GetAsync("/Blog"))
            {
                Assert.Equal(HttpStatusCode.OK, indexAfterCreate.StatusCode);
                Assert.Contains(marker, await indexAfterCreate.Content.ReadAsStringAsync(), StringComparison.Ordinal);
            }

            Assert.True(await redis.KeyExistsAsync(listKey), $"Index page was not cached under '{listKey}'.");

            string tagListKey = CacheKeys.BlogList(versionAfterCreate, 0, IndexPageSize, tag);

            using (HttpResponseMessage tagResponse = await this.fixture.Client.GetAsync($"/Blog/Tag/{tag}"))
            {
                Assert.Equal(HttpStatusCode.OK, tagResponse.StatusCode);
                Assert.Contains(marker, await tagResponse.Content.ReadAsStringAsync(), StringComparison.Ordinal);
            }

            Assert.True(await redis.KeyExistsAsync(tagListKey), $"Tag page was not cached under '{tagListKey}'.");

            using (HttpResponseMessage searchResponse = await this.fixture.Client.GetAsync($"/Blog?search={marker}"))
            {
                Assert.Equal(HttpStatusCode.OK, searchResponse.StatusCode);
                Assert.Contains(marker, await searchResponse.Content.ReadAsStringAsync(), StringComparison.Ordinal);
            }

            await DeleteEntryAsync(token, created.Id);

            long versionAfterDelete = await cache.GetVersionAsync(CacheKeys.BlogListVersion);
            Assert.True(versionAfterDelete > versionAfterCreate, "Deleting an entry must bump the list cache version.");

            using (HttpResponseMessage indexAfterDelete = await this.fixture.Client.GetAsync("/Blog"))
            {
                Assert.Equal(HttpStatusCode.OK, indexAfterDelete.StatusCode);
                // The orphaned tag may still be listed in the tag cloud, so assert on the entry header.
                Assert.DoesNotContain(header, await indexAfterDelete.Content.ReadAsStringAsync(), StringComparison.Ordinal);
            }

            string refreshedListKey = CacheKeys.BlogList(versionAfterDelete, 0, IndexPageSize, null);
            Assert.True(await redis.KeyExistsAsync(refreshedListKey), $"Index page was not cached under '{refreshedListKey}'.");
            Assert.NotEqual(listKey, refreshedListKey);
        }
        finally
        {
            await DeleteEntryAsync(token, created.Id);
        }
    }

    [Fact]
    public async Task AnonymousEntryPage_IsCachedInRedis_AndApiUpdateAndDeleteInvalidateIt_AndUnknownPermalinkIsNegativelyCached()
    {
        ICacheService cache = this.fixture.Services.GetRequiredService<ICacheService>();
        IDatabase redis = this.fixture.Redis.GetDatabase();

        string token = await LoginAsync();
        string marker = ShortId();
        string header = "Cache Detail " + marker;
        BlogEntryResponse created = await CreatePublishedEntryAsync(token, header, []);

        try
        {
            long entryVersion = await cache.GetVersionAsync(CacheKeys.BlogEntryVersion);
            string entryKey = CacheKeys.BlogEntry(entryVersion, created.Permalink);
            string entryUrl = "/Blog/" + created.Url;

            using (HttpResponseMessage entryResponse = await this.fixture.Client.GetAsync(entryUrl))
            {
                Assert.Equal(HttpStatusCode.OK, entryResponse.StatusCode);
                Assert.Contains(marker, await entryResponse.Content.ReadAsStringAsync(), StringComparison.Ordinal);
            }

            Assert.True(await redis.KeyExistsAsync(entryKey), $"Entry page was not cached under '{entryKey}'.");

            TimeSpan? entryTtl = await redis.KeyTimeToLiveAsync(entryKey);
            Assert.NotNull(entryTtl);
            Assert.InRange(entryTtl.Value, TimeSpan.FromSeconds(5), TimeSpan.FromMinutes(5));

            string unknownPermalink = "missing-" + marker;
            string unknownKey = CacheKeys.BlogEntry(entryVersion, unknownPermalink);

            using (HttpResponseMessage notFoundResponse =
                await this.fixture.Client.GetAsync($"/Blog/2026/01/01/{unknownPermalink}"))
            {
                Assert.Equal(HttpStatusCode.NotFound, notFoundResponse.StatusCode);
            }

            Assert.True(await redis.KeyExistsAsync(unknownKey), $"Unknown permalink was not cached under '{unknownKey}'.");

            TimeSpan? negativeTtl = await redis.KeyTimeToLiveAsync(unknownKey);
            Assert.NotNull(negativeTtl);
            Assert.InRange(negativeTtl.Value, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(30));

            using HttpResponseMessage updateResponse = await this.fixture.Client.SendAsync(CreateRequest(
                HttpMethod.Put,
                $"/api/blog-entries/{created.Id}",
                token,
                new BlogEntryRequest
                {
                    Header = header,
                    ShortContent = "Updated for cache test",
                    Content = "<p>Updated for cache test</p>",
                    Visible = true,
                    Tags = [],
                }));

            Assert.Equal(HttpStatusCode.OK, updateResponse.StatusCode);

            long updatedVersion = await cache.GetVersionAsync(CacheKeys.BlogEntryVersion);
            Assert.True(updatedVersion > entryVersion, "Updating an entry must bump the entry cache version.");

            using (HttpResponseMessage entryAfterUpdate = await this.fixture.Client.GetAsync(entryUrl))
            {
                Assert.Equal(HttpStatusCode.OK, entryAfterUpdate.StatusCode);
                Assert.Contains(
                    "Updated for cache test",
                    await entryAfterUpdate.Content.ReadAsStringAsync(),
                    StringComparison.Ordinal);
            }

            string updatedKey = CacheKeys.BlogEntry(updatedVersion, created.Permalink);
            Assert.True(await redis.KeyExistsAsync(updatedKey), $"Updated entry page was not cached under '{updatedKey}'.");

            await DeleteEntryAsync(token, created.Id);

            long deletedVersion = await cache.GetVersionAsync(CacheKeys.BlogEntryVersion);
            Assert.True(deletedVersion > updatedVersion, "Deleting an entry must bump the entry cache version.");

            using (HttpResponseMessage entryAfterDelete = await this.fixture.Client.GetAsync(entryUrl))
            {
                Assert.Equal(HttpStatusCode.NotFound, entryAfterDelete.StatusCode);
            }

            string deletedKey = CacheKeys.BlogEntry(deletedVersion, created.Permalink);
            Assert.True(await redis.KeyExistsAsync(deletedKey), $"Deleted entry must be negatively cached under '{deletedKey}'.");

            TimeSpan? deletedTtl = await redis.KeyTimeToLiveAsync(deletedKey);
            Assert.NotNull(deletedTtl);
            Assert.InRange(deletedTtl.Value, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(30));
        }
        finally
        {
            await DeleteEntryAsync(token, created.Id);
        }
    }

    private static string ShortId()
    {
        return Guid.NewGuid().ToString("N")[..8];
    }

    private static HttpRequestMessage CreateRequest(HttpMethod method, string requestUri, string token, object? body = null)
    {
        var request = new HttpRequestMessage(method, requestUri);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);

        if (body != null)
        {
            request.Content = JsonContent.Create(body);
        }

        return request;
    }

    private async Task<string> LoginAsync()
    {
        using HttpResponseMessage response = await this.fixture.Client.PostAsJsonAsync(
            "/api/auth/token",
            new TokenRequest { UserName = BlogApplicationFixture.AdminEmail, Password = BlogApplicationFixture.AdminPassword });

        response.EnsureSuccessStatusCode();

        TokenResponse? token = await response.Content.ReadFromJsonAsync<TokenResponse>();
        Assert.NotNull(token);
        return token.AccessToken;
    }

    private async Task<BlogEntryResponse> CreatePublishedEntryAsync(string token, string header, IReadOnlyList<string> tags)
    {
        using HttpResponseMessage response = await this.fixture.Client.SendAsync(CreateRequest(
            HttpMethod.Post,
            "/api/blog-entries",
            token,
            new BlogEntryRequest
            {
                Header = header,
                ShortContent = "Integration test entry",
                Content = "<p>Integration test entry</p>",
                Visible = true,
                Tags = [.. tags],
            }));

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);

        BlogEntryResponse? entry = await response.Content.ReadFromJsonAsync<BlogEntryResponse>();
        Assert.NotNull(entry);
        return entry;
    }

    private async Task DeleteEntryAsync(string token, Guid id)
    {
        using HttpResponseMessage response = await this.fixture.Client.SendAsync(CreateRequest(
            HttpMethod.Delete,
            $"/api/blog-entries/{id}",
            token));

        Assert.True(
            response.StatusCode == HttpStatusCode.NoContent || response.StatusCode == HttpStatusCode.NotFound,
            $"Unexpected status when cleaning up entry {id}: {(int)response.StatusCode}");
    }
}
