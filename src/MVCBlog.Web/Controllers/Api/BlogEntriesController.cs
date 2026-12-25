using System.Security.Claims;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using MVCBlog.Business;
using MVCBlog.Business.Commands;
using MVCBlog.Data;
using MVCBlog.Web.Models.Api;

namespace MVCBlog.Web.Controllers.Api;

/// <summary>
/// Read access to published blog entries and JWT-protected endpoints to manage all entries.
/// </summary>
[ApiController]
[Route("api/blog-entries")]
public class BlogEntriesController : ControllerBase
{
    private readonly EFUnitOfWork unitOfWork;

    private readonly ICommandHandler<AddOrUpdateBlogEntryCommand> addOrUpdateBlogEntryCommandHandler;

    private readonly ICommandHandler<DeleteBlogEntryCommand> deleteBlogEntryCommandHandler;

    public BlogEntriesController(
        EFUnitOfWork unitOfWork,
        ICommandHandler<AddOrUpdateBlogEntryCommand> addOrUpdateBlogEntryCommandHandler,
        ICommandHandler<DeleteBlogEntryCommand> deleteBlogEntryCommandHandler)
    {
        this.unitOfWork = unitOfWork;
        this.addOrUpdateBlogEntryCommandHandler = addOrUpdateBlogEntryCommandHandler;
        this.deleteBlogEntryCommandHandler = deleteBlogEntryCommandHandler;
    }

    /// <summary>
    /// Lists published blog entries.
    /// </summary>
    [HttpGet]
    [AllowAnonymous]
    [ProducesResponseType(typeof(PagedResponse<BlogEntrySummaryResponse>), StatusCodes.Status200OK)]
    public async Task<ActionResult<PagedResponse<BlogEntrySummaryResponse>>> List([FromQuery] BlogEntriesQuery query)
    {
        return this.Ok(await this.ListAsync(query, includeUnpublished: false));
    }

    /// <summary>
    /// Lists all blog entries (including drafts) for authenticated API consumers.
    /// </summary>
    [HttpGet("manage")]
    [Authorize(AuthenticationSchemes = JwtBearerDefaults.AuthenticationScheme)]
    [ProducesResponseType(typeof(PagedResponse<BlogEntrySummaryResponse>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status401Unauthorized)]
    public async Task<ActionResult<PagedResponse<BlogEntrySummaryResponse>>> ListForManagement([FromQuery] BlogEntriesQuery query)
    {
        return this.Ok(await this.ListAsync(query, includeUnpublished: true));
    }

    /// <summary>
    /// Gets a single published blog entry.
    /// </summary>
    /// <param name="id">The id of the blog entry.</param>
    [HttpGet("{id:guid}")]
    [AllowAnonymous]
    [ProducesResponseType(typeof(BlogEntryResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<ActionResult<BlogEntryResponse>> GetById(Guid id)
    {
        var entry = await this.LoadEntryAsync(id, includeUnpublished: false);
        return entry is null ? this.EntryNotFound(id) : this.Ok(ToResponse(entry));
    }

    /// <summary>
    /// Gets a single blog entry (also drafts) for authenticated API consumers.
    /// </summary>
    /// <param name="id">The id of the blog entry.</param>
    [HttpGet("manage/{id:guid}")]
    [Authorize(AuthenticationSchemes = JwtBearerDefaults.AuthenticationScheme)]
    [ProducesResponseType(typeof(BlogEntryResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<ActionResult<BlogEntryResponse>> GetByIdForManagement(Guid id)
    {
        var entry = await this.LoadEntryAsync(id, includeUnpublished: true);
        return entry is null ? this.EntryNotFound(id) : this.Ok(ToResponse(entry));
    }

    /// <summary>
    /// Creates a blog entry. The permalink is generated from the header.
    /// </summary>
    [HttpPost]
    [Authorize(AuthenticationSchemes = JwtBearerDefaults.AuthenticationScheme)]
    [ProducesResponseType(typeof(BlogEntryResponse), StatusCodes.Status201Created)]
    [ProducesResponseType(typeof(ValidationProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    public async Task<ActionResult<BlogEntryResponse>> Create(BlogEntryRequest request)
    {
        var userId = this.User.FindFirstValue(ClaimTypes.NameIdentifier);
        if (userId is null)
        {
            return this.UnauthorizedProblem();
        }

        var now = DateTimeOffset.UtcNow;
        var entity = new BlogEntry
        {
            Header = request.Header.Trim(),
            Permalink = string.Empty, // generated from the header by the command handler
            ShortContent = request.ShortContent,
            Content = request.Content,
            Visible = request.Visible,
            PublishDate = request.PublishDate ?? now,
            AuthorId = userId,
            CreatedOn = now,
        };

        try
        {
            await this.addOrUpdateBlogEntryCommandHandler.HandleAsync(
                new AddOrUpdateBlogEntryCommand(entity, NormalizeTags(request.Tags)));
        }
        catch (BusinessRuleException exception)
        {
            return this.PermalinkConflict(exception.Message);
        }

        var response = await this.LoadEntryResponseAsync(entity.Id);
        return this.CreatedAtAction(nameof(this.GetById), new { id = entity.Id }, response);
    }

    /// <summary>
    /// Updates a blog entry.
    /// </summary>
    /// <param name="id">The id of the blog entry.</param>
    /// <param name="request">The new data.</param>
    [HttpPut("{id:guid}")]
    [Authorize(AuthenticationSchemes = JwtBearerDefaults.AuthenticationScheme)]
    [ProducesResponseType(typeof(BlogEntryResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ValidationProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    public async Task<ActionResult<BlogEntryResponse>> Update(Guid id, BlogEntryRequest request)
    {
        var existing = await this.unitOfWork.BlogEntries
            .AsNoTracking()
            .SingleOrDefaultAsync(b => b.Id == id);

        if (existing is null)
        {
            return this.EntryNotFound(id);
        }

        var entity = new BlogEntry
        {
            Id = id,
            CreatedOn = existing.CreatedOn,
            Visits = existing.Visits,
            AuthorId = existing.AuthorId,
            Header = request.Header.Trim(),
            Permalink = string.IsNullOrWhiteSpace(request.Permalink) ? existing.Permalink : request.Permalink.Trim(),
            ShortContent = request.ShortContent,
            Content = request.Content,
            Visible = request.Visible,
            PublishDate = request.PublishDate ?? existing.PublishDate,
        };

        try
        {
            await this.addOrUpdateBlogEntryCommandHandler.HandleAsync(
                new AddOrUpdateBlogEntryCommand(entity, NormalizeTags(request.Tags)));
        }
        catch (BusinessRuleException exception)
        {
            return this.PermalinkConflict(exception.Message);
        }

        var response = await this.LoadEntryResponseAsync(id);
        return this.Ok(response);
    }

    /// <summary>
    /// Deletes a blog entry.
    /// </summary>
    /// <param name="id">The id of the blog entry.</param>
    [HttpDelete("{id:guid}")]
    [Authorize(AuthenticationSchemes = JwtBearerDefaults.AuthenticationScheme)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Delete(Guid id)
    {
        var exists = await this.unitOfWork.BlogEntries
            .AsNoTracking()
            .AnyAsync(b => b.Id == id);

        if (!exists)
        {
            return this.EntryNotFound(id);
        }

        await this.deleteBlogEntryCommandHandler.HandleAsync(new DeleteBlogEntryCommand(id));
        return this.NoContent();
    }

    private static string[] NormalizeTags(IEnumerable<string>? tags)
    {
        return (tags ?? [])
            .Select(t => t.Trim())
            .Where(t => t.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    private static BlogEntryResponse ToResponse(BlogEntry entry)
    {
        return new BlogEntryResponse(
            entry.Id,
            entry.Header,
            entry.Permalink,
            entry.ShortContent,
            entry.Content,
            entry.Visible,
            entry.PublishDate,
            entry.UpdateDate,
            entry.CreatedOn,
            entry.Visits,
            entry.AuthorId,
            entry.Author?.ToString(),
            GetTagNames(entry),
            entry.Url);
    }

    private static BlogEntrySummaryResponse ToSummary(BlogEntry entry)
    {
        return new BlogEntrySummaryResponse(
            entry.Id,
            entry.Header,
            entry.Permalink,
            entry.ShortContent,
            entry.PublishDate,
            entry.UpdateDate,
            entry.Visits,
            entry.Author?.ToString(),
            GetTagNames(entry),
            entry.Url);
    }

    private static List<string> GetTagNames(BlogEntry entry)
    {
        return entry.Tags?
            .Select(t => t.Tag?.Name)
            .Where(n => !string.IsNullOrEmpty(n))
            .Select(n => n!)
            .OrderBy(n => n, StringComparer.OrdinalIgnoreCase)
            .ToList() ?? [];
    }

    private async Task<PagedResponse<BlogEntrySummaryResponse>> ListAsync(BlogEntriesQuery query, bool includeUnpublished)
    {
        var entries = this.BuildQuery(query, includeUnpublished, DateTimeOffset.UtcNow);
        var total = await entries.CountAsync();

        var page = await entries
            .OrderByDescending(b => b.PublishDate)
            .ThenByDescending(b => b.CreatedOn)
            .Skip((query.Page - 1) * query.PageSize)
            .Take(query.PageSize)
            .ToListAsync();

        return new PagedResponse<BlogEntrySummaryResponse>(
            page.Select(ToSummary).ToList(),
            total,
            query.Page,
            query.PageSize);
    }

    private IQueryable<BlogEntry> BuildQuery(BlogEntriesQuery query, bool includeUnpublished, DateTimeOffset now)
    {
        IQueryable<BlogEntry> entries = this.unitOfWork.BlogEntries
            .AsNoTracking()
            .Include(b => b.Author)
            .Include(b => b.Tags!)
            .ThenInclude(t => t.Tag);

        if (!includeUnpublished)
        {
            entries = entries.Where(b => b.Visible && b.PublishDate <= now);
        }

        if (!string.IsNullOrEmpty(query.Tag))
        {
            entries = entries.Where(b => b.Tags!.Any(t => t.Tag!.Name == query.Tag));
        }

        if (!string.IsNullOrEmpty(query.Search))
        {
            foreach (var item in query.Search.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            {
                entries = entries.Where(b => b.Header.Contains(item));
            }
        }

        return entries;
    }

    private async Task<BlogEntry?> LoadEntryAsync(Guid id, bool includeUnpublished)
    {
        var query = this.unitOfWork.BlogEntries
            .AsNoTracking()
            .Include(b => b.Author)
            .Include(b => b.Tags!)
            .ThenInclude(t => t.Tag)
            .Where(b => b.Id == id);

        if (!includeUnpublished)
        {
            var now = DateTimeOffset.UtcNow;
            query = query.Where(b => b.Visible && b.PublishDate <= now);
        }

        return await query.SingleOrDefaultAsync();
    }

    private async Task<BlogEntryResponse> LoadEntryResponseAsync(Guid id)
    {
        var entry = await this.LoadEntryAsync(id, includeUnpublished: true)
            ?? throw new InvalidOperationException($"Blog entry {id} was not found after it was saved.");

        return ToResponse(entry);
    }

    private ActionResult EntryNotFound(Guid id)
    {
        return this.Problem(
            title: "Blog entry not found",
            detail: $"No blog entry with id '{id}' exists.",
            statusCode: StatusCodes.Status404NotFound);
    }

    private ActionResult PermalinkConflict(string message)
    {
        return this.Problem(
            title: "Permalink already in use",
            detail: message,
            statusCode: StatusCodes.Status409Conflict);
    }

    private ActionResult UnauthorizedProblem()
    {
        return this.Problem(
            title: "Unauthorized",
            detail: "The access token does not identify a user.",
            statusCode: StatusCodes.Status401Unauthorized);
    }
}
