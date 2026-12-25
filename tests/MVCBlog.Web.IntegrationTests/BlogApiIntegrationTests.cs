using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using MVCBlog.Web.IntegrationTests.Fixtures;
using MVCBlog.Web.Models.Api;
using Xunit;

namespace MVCBlog.Web.IntegrationTests;

/// <summary>
/// End-to-end tests of the JSON API (JWT authentication, CRUD, filters and ProblemDetails)
/// against the real application, a real SQL Server database and a real Redis cache.
/// Every test creates its own entries with a unique header so the tests can share the database.
/// </summary>
[Collection(BlogApplicationCollection.Name)]
public sealed class BlogApiIntegrationTests
{
    private readonly BlogApplicationFixture fixture;

    public BlogApiIntegrationTests(BlogApplicationFixture fixture)
    {
        this.fixture = fixture;
    }

    [Fact]
    public async Task Token_WithInvalidCredentials_ReturnsProblemDetails401()
    {
        using HttpResponseMessage response = await this.fixture.Client.PostAsJsonAsync(
            "/api/auth/token",
            new TokenRequest { UserName = BlogApplicationFixture.AdminEmail, Password = "definitely-wrong" });

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);

        JsonElement problem = await ReadProblemAsync(response);
        Assert.Equal("Invalid credentials", problem.GetProperty("title").GetString());
        Assert.False(string.IsNullOrWhiteSpace(problem.GetProperty("detail").GetString()));
    }

    [Fact]
    public async Task Token_WithValidCredentials_ReturnsJwt_AndMeReturnsCurrentUser()
    {
        using HttpResponseMessage tokenResponse = await this.fixture.Client.PostAsJsonAsync(
            "/api/auth/token",
            new TokenRequest { UserName = BlogApplicationFixture.AdminEmail, Password = BlogApplicationFixture.AdminPassword });

        Assert.Equal(HttpStatusCode.OK, tokenResponse.StatusCode);

        TokenResponse? token = await tokenResponse.Content.ReadFromJsonAsync<TokenResponse>();
        Assert.NotNull(token);
        Assert.Equal("Bearer", token.TokenType);
        Assert.False(string.IsNullOrWhiteSpace(token.AccessToken));
        Assert.True(token.ExpiresAt > DateTimeOffset.UtcNow);

        using var me = new HttpRequestMessage(HttpMethod.Get, "/api/auth/me");
        me.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token.AccessToken);

        using HttpResponseMessage meResponse = await this.fixture.Client.SendAsync(me);
        Assert.Equal(HttpStatusCode.OK, meResponse.StatusCode);

        CurrentUserResponse? user = await meResponse.Content.ReadFromJsonAsync<CurrentUserResponse>();
        Assert.NotNull(user);
        Assert.Equal(BlogApplicationFixture.AdminEmail, user.Email);
        Assert.Equal("Api", user.FirstName);
        Assert.Equal("Admin", user.LastName);
    }

    [Fact]
    public async Task ProtectedEndpoints_WithoutToken_ReturnProblemDetails401()
    {
        using HttpResponseMessage listResponse = await this.fixture.Client.GetAsync("/api/blog-entries/manage");

        Assert.Equal(HttpStatusCode.Unauthorized, listResponse.StatusCode);
        Assert.Contains("Bearer", listResponse.Headers.WwwAuthenticate.ToString(), StringComparison.Ordinal);

        JsonElement listProblem = await ReadProblemAsync(listResponse);
        Assert.Equal("Unauthorized", listProblem.GetProperty("title").GetString());

        using var createRequest = new HttpRequestMessage(HttpMethod.Post, "/api/blog-entries")
        {
            Content = JsonContent.Create(new BlogEntryRequest { Header = "Not allowed", ShortContent = "No token" }),
        };

        using HttpResponseMessage createResponse = await this.fixture.Client.SendAsync(createRequest);

        Assert.Equal(HttpStatusCode.Unauthorized, createResponse.StatusCode);
        await ReadProblemAsync(createResponse);
    }

    [Fact]
    public async Task CreateEntry_WithValidRequest_Returns201WithGeneratedPermalinkAndDeduplicatedTags()
    {
        string token = await LoginAsync();
        string header = "Api Create " + ShortId();
        string expectedPermalink = header.ToLowerInvariant().Replace(' ', '-');

        using HttpResponseMessage response = await this.fixture.Client.SendAsync(CreateRequest(
            HttpMethod.Post,
            "/api/blog-entries",
            token,
            new BlogEntryRequest
            {
                Header = "  " + header + "  ",
                ShortContent = "Short intro",
                Content = "<p>Full content</p>",
                Visible = true,
                Tags = ["EF Core", "ef core", "C#", " C# "],
            }));

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);

        BlogEntryResponse? created = await response.Content.ReadFromJsonAsync<BlogEntryResponse>();
        Assert.NotNull(created);
        Assert.Equal(header, created.Header);
        Assert.Equal(expectedPermalink, created.Permalink);
        Assert.True(created.Visible);
        Assert.Equal("Api Admin", created.AuthorName);
        Assert.Equal(2, created.Tags.Count);
        Assert.Contains("EF Core", created.Tags);
        Assert.Contains("C#", created.Tags);
        Assert.NotNull(response.Headers.Location);

        try
        {
            using HttpResponseMessage getResponse = await this.fixture.Client.GetAsync($"/api/blog-entries/{created.Id}");

            Assert.Equal(HttpStatusCode.OK, getResponse.StatusCode);

            BlogEntryResponse? fetched = await getResponse.Content.ReadFromJsonAsync<BlogEntryResponse>();
            Assert.NotNull(fetched);
            Assert.Equal(created.Id, fetched.Id);
            Assert.Equal(created.Header, fetched.Header);
        }
        finally
        {
            await DeleteEntryAsync(token, created.Id);
        }
    }

    [Fact]
    public async Task CreateEntry_WithDuplicateHeaderPermalink_ReturnsProblemDetails409()
    {
        string token = await LoginAsync();
        string header = "Api Conflict " + ShortId();
        BlogEntryResponse first = await CreatePublishedEntryAsync(token, header, []);

        try
        {
            using HttpResponseMessage duplicate = await this.fixture.Client.SendAsync(CreateRequest(
                HttpMethod.Post,
                "/api/blog-entries",
                token,
                new BlogEntryRequest { Header = header, ShortContent = "Duplicated header", Visible = true }));

            Assert.Equal(HttpStatusCode.Conflict, duplicate.StatusCode);

            JsonElement problem = await ReadProblemAsync(duplicate);
            Assert.Equal("Permalink already in use", problem.GetProperty("title").GetString());
            Assert.Contains(first.Permalink, problem.GetProperty("detail").GetString(), StringComparison.Ordinal);
        }
        finally
        {
            await DeleteEntryAsync(token, first.Id);
        }
    }

    [Fact]
    public async Task ValidationErrors_ReturnProblemDetails400_AndUnknownEntryReturnsProblemDetails404()
    {
        string token = await LoginAsync();

        using HttpResponseMessage validationResponse = await this.fixture.Client.SendAsync(CreateRequest(
            HttpMethod.Post,
            "/api/blog-entries",
            token,
            new BlogEntryRequest { Header = string.Empty, ShortContent = string.Empty }));

        Assert.Equal(HttpStatusCode.BadRequest, validationResponse.StatusCode);

        JsonElement validationProblem = await ReadProblemAsync(validationResponse);
        JsonElement errors = validationProblem.GetProperty("errors");
        Assert.True(errors.TryGetProperty("Header", out _));
        Assert.True(errors.TryGetProperty("ShortContent", out _));

        using HttpResponseMessage queryResponse = await this.fixture.Client.GetAsync("/api/blog-entries?pageSize=500");

        Assert.Equal(HttpStatusCode.BadRequest, queryResponse.StatusCode);

        JsonElement queryProblem = await ReadProblemAsync(queryResponse);
        Assert.True(queryProblem.GetProperty("errors").TryGetProperty("PageSize", out _));

        Guid unknownId = Guid.NewGuid();

        using HttpResponseMessage notFoundResponse = await this.fixture.Client.GetAsync($"/api/blog-entries/{unknownId}");

        Assert.Equal(HttpStatusCode.NotFound, notFoundResponse.StatusCode);

        JsonElement notFoundProblem = await ReadProblemAsync(notFoundResponse);
        Assert.Equal("Blog entry not found", notFoundProblem.GetProperty("title").GetString());
        Assert.Contains(unknownId.ToString(), notFoundProblem.GetProperty("detail").GetString(), StringComparison.Ordinal);

        using HttpResponseMessage putResponse = await this.fixture.Client.SendAsync(CreateRequest(
            HttpMethod.Put,
            $"/api/blog-entries/{unknownId}",
            token,
            new BlogEntryRequest { Header = "Missing", ShortContent = "Does not exist", Visible = true }));

        Assert.Equal(HttpStatusCode.NotFound, putResponse.StatusCode);
        await ReadProblemAsync(putResponse);
    }

    [Fact]
    public async Task DraftEntry_IsHiddenFromAnonymousEndpoints_AndBecomesPublicAfterUpdate()
    {
        string token = await LoginAsync();
        string marker = ShortId();
        string header = "Api Draft " + marker;

        using HttpResponseMessage createResponse = await this.fixture.Client.SendAsync(CreateRequest(
            HttpMethod.Post,
            "/api/blog-entries",
            token,
            new BlogEntryRequest { Header = header, ShortContent = "Unpublished draft", Visible = false }));

        Assert.Equal(HttpStatusCode.Created, createResponse.StatusCode);

        BlogEntryResponse? draft = await createResponse.Content.ReadFromJsonAsync<BlogEntryResponse>();
        Assert.NotNull(draft);
        Assert.False(draft.Visible);

        try
        {
            using HttpResponseMessage anonymousGet = await this.fixture.Client.GetAsync($"/api/blog-entries/{draft.Id}");

            Assert.Equal(HttpStatusCode.NotFound, anonymousGet.StatusCode);
            await ReadProblemAsync(anonymousGet);

            using var manageGet = new HttpRequestMessage(HttpMethod.Get, $"/api/blog-entries/manage/{draft.Id}");
            manageGet.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);

            using HttpResponseMessage manageGetResponse = await this.fixture.Client.SendAsync(manageGet);

            Assert.Equal(HttpStatusCode.OK, manageGetResponse.StatusCode);

            BlogEntryResponse? managed = await manageGetResponse.Content.ReadFromJsonAsync<BlogEntryResponse>();
            Assert.NotNull(managed);
            Assert.False(managed.Visible);

            using var manageList = new HttpRequestMessage(HttpMethod.Get, $"/api/blog-entries/manage?search={marker}");
            manageList.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);

            using HttpResponseMessage manageListResponse = await this.fixture.Client.SendAsync(manageList);

            Assert.Equal(HttpStatusCode.OK, manageListResponse.StatusCode);

            PagedResponse<BlogEntrySummaryResponse>? managedPage =
                await manageListResponse.Content.ReadFromJsonAsync<PagedResponse<BlogEntrySummaryResponse>>();
            Assert.NotNull(managedPage);
            Assert.Contains(managedPage.Items, item => item.Id == draft.Id);

            using HttpResponseMessage publicSearch = await this.fixture.Client.GetAsync($"/api/blog-entries?search={marker}");

            Assert.Equal(HttpStatusCode.OK, publicSearch.StatusCode);

            PagedResponse<BlogEntrySummaryResponse>? publicPage =
                await publicSearch.Content.ReadFromJsonAsync<PagedResponse<BlogEntrySummaryResponse>>();
            Assert.NotNull(publicPage);
            Assert.Empty(publicPage.Items);

            using HttpResponseMessage updateResponse = await this.fixture.Client.SendAsync(CreateRequest(
                HttpMethod.Put,
                $"/api/blog-entries/{draft.Id}",
                token,
                new BlogEntryRequest
                {
                    Header = header,
                    ShortContent = "Now published",
                    Visible = true,
                    Tags = ["Release"],
                }));

            Assert.Equal(HttpStatusCode.OK, updateResponse.StatusCode);

            BlogEntryResponse? updated = await updateResponse.Content.ReadFromJsonAsync<BlogEntryResponse>();
            Assert.NotNull(updated);
            Assert.True(updated.Visible);
            Assert.Equal(draft.Permalink, updated.Permalink);

            using HttpResponseMessage publicGet = await this.fixture.Client.GetAsync($"/api/blog-entries/{draft.Id}");

            Assert.Equal(HttpStatusCode.OK, publicGet.StatusCode);

            using HttpResponseMessage publicSearchAfterUpdate =
                await this.fixture.Client.GetAsync($"/api/blog-entries?search={marker}");

            PagedResponse<BlogEntrySummaryResponse>? pageAfterUpdate =
                await publicSearchAfterUpdate.Content.ReadFromJsonAsync<PagedResponse<BlogEntrySummaryResponse>>();
            Assert.NotNull(pageAfterUpdate);
            Assert.Contains(pageAfterUpdate.Items, item => item.Id == draft.Id);
        }
        finally
        {
            await DeleteEntryAsync(token, draft.Id);
        }
    }

    [Fact]
    public async Task UpdateAndDelete_WorkThroughApi_AndDeletingTwiceReturnsProblemDetails404()
    {
        string token = await LoginAsync();
        string originalHeader = "Api Update " + ShortId();
        BlogEntryResponse created = await CreatePublishedEntryAsync(token, originalHeader, ["Before"]);

        using HttpResponseMessage updateResponse = await this.fixture.Client.SendAsync(CreateRequest(
            HttpMethod.Put,
            $"/api/blog-entries/{created.Id}",
            token,
            new BlogEntryRequest
            {
                Header = "Api Updated " + ShortId(),
                ShortContent = "Updated summary",
                Content = "<p>Updated content</p>",
                Visible = true,
                Tags = ["After", "Second"],
            }));

        Assert.Equal(HttpStatusCode.OK, updateResponse.StatusCode);

        BlogEntryResponse? updated = await updateResponse.Content.ReadFromJsonAsync<BlogEntryResponse>();
        Assert.NotNull(updated);
        Assert.StartsWith("Api Updated ", updated.Header, StringComparison.Ordinal);
        Assert.Equal("Updated summary", updated.ShortContent);
        Assert.Equal(created.Permalink, updated.Permalink);
        Assert.Equal(["After", "Second"], updated.Tags.OrderBy(t => t, StringComparer.OrdinalIgnoreCase).ToArray());

        using HttpResponseMessage deleteResponse = await this.fixture.Client.SendAsync(CreateRequest(
            HttpMethod.Delete,
            $"/api/blog-entries/{created.Id}",
            token));

        Assert.Equal(HttpStatusCode.NoContent, deleteResponse.StatusCode);

        using HttpResponseMessage getAfterDelete = await this.fixture.Client.GetAsync($"/api/blog-entries/{created.Id}");

        Assert.Equal(HttpStatusCode.NotFound, getAfterDelete.StatusCode);
        await ReadProblemAsync(getAfterDelete);

        using HttpResponseMessage secondDelete = await this.fixture.Client.SendAsync(CreateRequest(
            HttpMethod.Delete,
            $"/api/blog-entries/{created.Id}",
            token));

        Assert.Equal(HttpStatusCode.NotFound, secondDelete.StatusCode);
        await ReadProblemAsync(secondDelete);
    }

    [Fact]
    public async Task List_FiltersByTagAndSearch_AndAppliesPagination()
    {
        string token = await LoginAsync();
        string marker = ShortId();
        string tagA = "tag-a-" + marker;
        string tagB = "tag-b-" + marker;

        BlogEntryResponse first = await CreatePublishedEntryAsync(token, $"Filter Alpha {marker}", [tagA]);
        BlogEntryResponse second = await CreatePublishedEntryAsync(token, $"Filter Beta {marker}", [tagB]);

        try
        {
            using HttpResponseMessage byMarker =
                await this.fixture.Client.GetAsync($"/api/blog-entries?search={marker}");

            PagedResponse<BlogEntrySummaryResponse>? markerPage =
                await byMarker.Content.ReadFromJsonAsync<PagedResponse<BlogEntrySummaryResponse>>();
            Assert.NotNull(markerPage);
            Assert.Equal(2, markerPage.Total);
            Assert.Equal(
                new[] { first.Id, second.Id }.OrderBy(i => i),
                markerPage.Items.Select(i => i.Id).OrderBy(i => i));

            using HttpResponseMessage byTag =
                await this.fixture.Client.GetAsync($"/api/blog-entries?search={marker}&tag={tagA}");

            PagedResponse<BlogEntrySummaryResponse>? tagPage =
                await byTag.Content.ReadFromJsonAsync<PagedResponse<BlogEntrySummaryResponse>>();
            Assert.NotNull(tagPage);
            Assert.Equal(1, tagPage.Total);
            BlogEntrySummaryResponse only = Assert.Single(tagPage.Items);
            Assert.Equal(first.Id, only.Id);
            Assert.Contains(tagA, only.Tags);

            using HttpResponseMessage secondPage =
                await this.fixture.Client.GetAsync($"/api/blog-entries?search={marker}&page=2&pageSize=1");

            PagedResponse<BlogEntrySummaryResponse>? paged =
                await secondPage.Content.ReadFromJsonAsync<PagedResponse<BlogEntrySummaryResponse>>();
            Assert.NotNull(paged);
            Assert.Equal(2, paged.Total);
            Assert.Equal(2, paged.Page);
            Assert.Equal(1, paged.PageSize);
            Assert.Single(paged.Items);
        }
        finally
        {
            await DeleteEntryAsync(token, first.Id);
            await DeleteEntryAsync(token, second.Id);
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

    private static async Task<JsonElement> ReadProblemAsync(HttpResponseMessage response)
    {
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);

        using JsonDocument document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        JsonElement root = document.RootElement.Clone();

        Assert.Equal((int)response.StatusCode, root.GetProperty("status").GetInt32());
        Assert.False(string.IsNullOrWhiteSpace(root.GetProperty("title").GetString()));

        return root;
    }

    private static async Task<string> LoginAsync(BlogApplicationFixture fixture)
    {
        using HttpResponseMessage response = await fixture.Client.PostAsJsonAsync(
            "/api/auth/token",
            new TokenRequest { UserName = BlogApplicationFixture.AdminEmail, Password = BlogApplicationFixture.AdminPassword });

        response.EnsureSuccessStatusCode();

        TokenResponse? token = await response.Content.ReadFromJsonAsync<TokenResponse>();
        Assert.NotNull(token);
        return token.AccessToken;
    }

    private static async Task<BlogEntryResponse> CreatePublishedEntryAsync(
        BlogApplicationFixture fixture,
        string token,
        string header,
        IReadOnlyList<string> tags)
    {
        using HttpResponseMessage response = await fixture.Client.SendAsync(CreateRequest(
            HttpMethod.Post,
            "/api/blog-entries",
            token,
            new BlogEntryRequest
            {
                Header = header,
                ShortContent = "Integration test entry",
                Visible = true,
                Tags = [.. tags],
            }));

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);

        BlogEntryResponse? entry = await response.Content.ReadFromJsonAsync<BlogEntryResponse>();
        Assert.NotNull(entry);
        return entry;
    }

    private static async Task DeleteEntryAsync(BlogApplicationFixture fixture, string token, Guid id)
    {
        using HttpResponseMessage response = await fixture.Client.SendAsync(CreateRequest(
            HttpMethod.Delete,
            $"/api/blog-entries/{id}",
            token));

        Assert.True(
            response.StatusCode == HttpStatusCode.NoContent || response.StatusCode == HttpStatusCode.NotFound,
            $"Unexpected status when cleaning up entry {id}: {(int)response.StatusCode}");
    }

    private Task<string> LoginAsync()
    {
        return LoginAsync(this.fixture);
    }

    private Task<BlogEntryResponse> CreatePublishedEntryAsync(string token, string header, IReadOnlyList<string> tags)
    {
        return CreatePublishedEntryAsync(this.fixture, token, header, tags);
    }

    private Task DeleteEntryAsync(string token, Guid id)
    {
        return DeleteEntryAsync(this.fixture, token, id);
    }
}
