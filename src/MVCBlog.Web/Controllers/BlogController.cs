using System.Text;
using System.Xml;
using Markdig;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Microsoft.SyndicationFeed;
using Microsoft.SyndicationFeed.Rss;
using MVCBlog.Business;
using MVCBlog.Business.Caching;
using MVCBlog.Business.Commands;
using MVCBlog.Business.IO;
using MVCBlog.Data;
using MVCBlog.Web.Infrastructure.Mvc;
using MVCBlog.Web.Infrastructure.Paging;
using MVCBlog.Web.Models.Blog;

namespace MVCBlog.Web.Controllers;

public class BlogController : Controller
{
    private const int EntriesPerPage = 10;

    private readonly EFUnitOfWork unitOfWork;

    private readonly IBlogEntryFileFileProvider fileProvider;

    private readonly ICommandHandler<AddBlogEntryCommentCommand> addBlogEntryCommentCommandHandler;

    private readonly ICommandHandler<DeleteBlogEntryCommentCommand> deleteBlogEntryCommentCommandHander;

    private readonly ICommandHandler<IncrementBlogEntryVisitsCommand> incrementBlogEntryVisitsCommand;

    private readonly ICommandHandler<IncrementBlogEntryFileCounterCommand> incrementBlogEntryFileCounterCommandHandler;

    private readonly BlogSettings blogSettings;

    private readonly ICacheService cacheService;

    private readonly CacheOptions cacheOptions;

    public BlogController(
        EFUnitOfWork unitOfWork,
        IBlogEntryFileFileProvider fileProvider,
        ICommandHandler<AddBlogEntryCommentCommand> addBlogEntryCommentCommandHandler,
        ICommandHandler<DeleteBlogEntryCommentCommand> deleteBlogEntryCommentCommandHander,
        ICommandHandler<IncrementBlogEntryVisitsCommand> incrementBlogEntryVisitsCommand,
        ICommandHandler<IncrementBlogEntryFileCounterCommand> incrementBlogEntryFileCounterCommandHandler,
        IOptions<BlogSettings> optionsAccessor,
        ICacheService cacheService,
        IOptions<CacheOptions> cacheOptionsAccessor)
    {
        this.unitOfWork = unitOfWork;
        this.fileProvider = fileProvider;

        this.addBlogEntryCommentCommandHandler = addBlogEntryCommentCommandHandler;
        this.deleteBlogEntryCommentCommandHander = deleteBlogEntryCommentCommandHander;
        this.incrementBlogEntryVisitsCommand = incrementBlogEntryVisitsCommand;
        this.incrementBlogEntryFileCounterCommandHandler = incrementBlogEntryFileCounterCommandHandler;

        this.blogSettings = optionsAccessor.Value;
        this.cacheService = cacheService;
        this.cacheOptions = cacheOptionsAccessor.Value;
    }

    [Route("")]
    [Route("[controller]")]
    [Route("[controller]/Index")]
    [Route("[controller]/Tag/{tag}")]
    public async Task<ActionResult> Index(Paging<BlogEntry> paging, string? tag, string? search)
    {
        paging.SetSortExpression(p => p.PublishDate);
        paging.SortDirection = SortDirection.Descending;
        paging.Top = EntriesPerPage;

        CachedIndexPage page;

        // Search results depend on arbitrary user input and are neither cached nor served from cache.
        if (this.CanUseCache() && string.IsNullOrEmpty(search))
        {
            Func<Task<CachedIndexPage?>> loadFromDatabase = async () => await this.LoadIndexPageAsync(paging, tag, search);

            page = await this.cacheService.GetOrCreateVersionedAsync(
                CacheKeys.BlogListVersion,
                version => CacheKeys.BlogList(version, paging.Skip, paging.Top, tag),
                this.cacheOptions.ListTimeToLive,
                this.cacheOptions.NotFoundTimeToLive,
                loadFromDatabase,
                this.cacheOptions,
                this.Request.HttpContext.RequestAborted)
                ?? await this.LoadIndexPageAsync(paging, tag, search);
        }
        else
        {
            page = await this.LoadIndexPageAsync(paging, tag, search);
        }

        var model = new IndexViewModel(page.CreatePagedResult(paging), page.Tags, page.PopularBlogEntries)
        {
            Tag = tag,
            Search = search
        };

        return this.View(model);
    }

    /// <summary>
    /// Shows a single <see cref="BlogEntry"/>.
    /// </summary>
    /// <param name="id">The id.</param>
    /// <returns>A view showing a single <see cref="BlogEntry"/>.</returns>
    [Route("[controller]/{year:int}/{month:int}/{day:int}/{id}")]
    public async Task<ActionResult> Entry(string id)
    {
        var model = await this.GetEntryViewModelAsync(id);

        if (model == null)
        {
            return this.NotFound();
        }

        if (this.User.Identity == null || !this.User.Identity.IsAuthenticated)
        {
            await this.incrementBlogEntryVisitsCommand.HandleAsync(new IncrementBlogEntryVisitsCommand(model.BlogEntry.Id));

            model.BlogEntry.Visits++;
        }

        return this.View(model);
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    [SpamProtection]
    [Route("[controller]/{year:int}/{month:int}/{day:int}/{id}")]
    public async Task<ActionResult> Entry(string id, EntryViewModel model)
    {
        var entry = await this.GetByPermalink(id);

        if (entry == null)
        {
            return this.NotFound();
        }

        this.ModelState.Remove(nameof(EntryViewModel.BlogEntry));
        this.ModelState.Remove(nameof(EntryViewModel.RelatedBlogEntries));

        if (!this.ModelState.IsValid)
        {
            model.BlogEntry = entry;
            model.RelatedBlogEntries = await this.GetRelatedBlogEntries(entry);

            return this.View(model);
        }

        var blogEntryComment = new BlogEntryComment()
        {
            Name = model.Comment.Name,
            Comment = model.Comment.Comment,
            Email = model.Comment.Email,
            Homepage = model.Comment.Homepage,
            AdminPost = this.User.Identity != null && this.User.Identity.IsAuthenticated,
            BlogEntryId = entry.Id
        };

        await this.addBlogEntryCommentCommandHandler.HandleAsync(new AddBlogEntryCommentCommand(blogEntryComment)
        {
            Referer = this.Request.GetTypedHeaders().Referer?.ToString()
        });

        return this.RedirectToAction(nameof(this.Entry), new { Id = id });
    }

    /// <summary>
    /// Returns an RSS-Feed of all <see cref="BlogEntry">BlogEntries</see>.
    /// </summary>
    /// <returns>RSS-Feed of all <see cref="BlogEntry">BlogEntries</see>.</returns>
    [ResponseCache(Duration = 3600)]
    public async Task<ActionResult> Feed()
    {
        var entries = await this.unitOfWork.BlogEntries
            .Include(b => b.Author)
            .Include(b => b.Tags!)
            .ThenInclude(t => t.Tag)
            .AsNoTracking()
            .Where(b => b.Visible && b.PublishDate <= DateTimeOffset.UtcNow)
            .OrderByDescending(b => b.PublishDate)
            .ToListAsync();

        string baseUrl = $"{this.Request.Scheme}://{this.Request.Host}{this.Request.PathBase}";

        using (var sw = new StringWriterWithEncoding(Encoding.UTF8))
        {
            using (XmlWriter xmlWriter = XmlWriter.Create(sw, new XmlWriterSettings() { Async = true, Indent = true }))
            {
                var writer = new RssFeedWriter(xmlWriter);
                await writer.WriteTitle(this.blogSettings.BlogName);
                await writer.WriteDescription(this.blogSettings.BlogDescription);
                await writer.Write(new SyndicationLink(new Uri(baseUrl)));
                await writer.WriteRaw($"<atom:link href=\"{baseUrl}/Blog/{nameof(this.Feed)}\" rel=\"self\" type=\"application/rss+xml\" xmlns:atom=\"http://www.w3.org/2005/Atom\" />");
                await writer.Write(new SyndicationImage(new Uri($"{baseUrl}/apple-touch-icon_192.png"))
                {
                    Title = this.blogSettings.BlogName,
                    Description = this.blogSettings.BlogDescription,
                    Link = new SyndicationLink(new Uri(baseUrl))
                });

                if (entries.Count > 0)
                {
                    await writer.WritePubDate(entries[0].PublishDate);
                }

                var pipeline = new MarkdownPipelineBuilder()
                    .UseAdvancedExtensions()
                    .Build();

                foreach (var blogEntry in entries)
                {
                    var syndicationItem = new SyndicationItem()
                    {
                        Id = blogEntry.Id.ToString(),
                        Title = blogEntry.Header,
                        Published = blogEntry.PublishDate,
                        LastUpdated = blogEntry.PublishDate > blogEntry.UpdateDate ? blogEntry.PublishDate : blogEntry.UpdateDate,
                        Description = $"{Markdown.ToHtml(blogEntry.ShortContent, pipeline)}{(blogEntry.Content != null ? Markdown.ToHtml(blogEntry.Content, pipeline) : string.Empty)}"
                    };

                    syndicationItem.AddLink(new SyndicationLink(new Uri($"{baseUrl}/Blog/{blogEntry.Url}")));

                    syndicationItem.AddContributor(new SyndicationPerson(blogEntry.Author!.UserName, blogEntry.Author.Email));

                    foreach (var tag in blogEntry.Tags!)
                    {
                        syndicationItem.AddCategory(new SyndicationCategory(tag.Tag!.Name));
                    }

                    await writer.Write(syndicationItem);
                }

                xmlWriter.Flush();
            }

            return this.Content(sw.ToString(), "application/rss+xml");
        }
    }

    /// <summary>
    /// Deletes the <see cref="Comment"/> with the given id.
    /// </summary>
    /// <param name="id">The id.</param>
    /// <returns>A view showing all <see cref="BlogEntry">BlogEntries</see>.</returns>
    [Authorize]
    public async Task<ActionResult> DeleteComment(Guid id)
    {
        await this.deleteBlogEntryCommentCommandHander.HandleAsync(new DeleteBlogEntryCommentCommand(id));

        return this.Redirect(this.Request.Headers.Referer!);
    }

    /// <summary>
    /// Streams the <see cref="BlogEntryFile"/> with the given id.
    /// </summary>
    /// <param name="id">The id.</param>
    /// <returns>The <see cref="BlogEntryFile"/> as Download.</returns>
    public async Task<ActionResult> Download(Guid id)
    {
        var blogEntryFile = await this.unitOfWork.BlogEntryFiles
            .AsNoTracking()
            .SingleOrDefaultAsync(b => b.Id == id);

        if (blogEntryFile == null)
        {
            return this.NotFound();
        }

        if (this.User.Identity == null || !this.User.Identity.IsAuthenticated)
        {
            await this.incrementBlogEntryFileCounterCommandHandler.HandleAsync(new IncrementBlogEntryFileCounterCommand(blogEntryFile.Id));
        }

        var data = await this.fileProvider.GetFileAsync(blogEntryFile.Path);

        var file = new FileContentResult(data, "application/octet-stream");
        file.FileDownloadName = blogEntryFile.Name;
        return file;
    }

    /// <summary>
    /// Loads the data of a blog entry list page from the database.
    /// </summary>
    /// <param name="paging">The paging settings.</param>
    /// <param name="tag">The optional tag filter.</param>
    /// <param name="search">The optional search term.</param>
    /// <returns>The data of the list page.</returns>
    private async Task<CachedIndexPage> LoadIndexPageAsync(Paging<BlogEntry> paging, string? tag, string? search)
    {
        var query = this.unitOfWork.BlogEntries
                        .Include(b => b.Author)
                        .Include(b => b.Tags!)
                        .ThenInclude(b => b.Tag)
                        .AsNoTracking()
                        .Where(e => (e.Visible && e.PublishDate <= DateTimeOffset.Now)
                            || (this.User.Identity != null && this.User.Identity.IsAuthenticated));

        if (!string.IsNullOrEmpty(tag))
        {
            query = query.Where(e => e.Tags!.Any(t => t.Tag!.Name == tag));
        }

        if (!string.IsNullOrEmpty(search))
        {
            foreach (var item in search.Split([' '], StringSplitOptions.RemoveEmptyEntries))
            {
                query = query.Where(e => e.Header.Contains(item));
            }
        }

        var entries = await query.GetPagedResultAsync(paging);
        var tags = await this.unitOfWork.Tags
            .AsNoTracking()
            .OrderBy(t => t.Name)
            .ToListAsync();
        var popularBlogEntries = await this.unitOfWork.BlogEntries
            .AsNoTracking()
            .Where(e => (e.Visible && e.PublishDate <= DateTimeOffset.Now)
                || (this.User.Identity != null && this.User.Identity.IsAuthenticated))
            .OrderByDescending(b => b.Visits)
            .Take(5)
            .ToListAsync();

        var page = new CachedIndexPage
        {
            Entries = entries.ToList(),
            TotalNumberOfItems = entries.TotalNumberOfItems,
            Tags = tags,
            PopularBlogEntries = popularBlogEntries
        };

        if (page.TotalNumberOfItems > 0)
        {
            var ids = page.Entries.Select(e => e.Id).ToList();

            var blogEntryComments = await this.unitOfWork.BlogEntryComments
                .AsNoTracking()
                .Where(b => ids.Contains(b.BlogEntryId!.Value))
                .ToListAsync();

            foreach (var entry in page.Entries)
            {
                entry.BlogEntryComments = blogEntryComments.Where(b => b.BlogEntryId == entry.Id).ToList();
            }
        }

        return page;
    }

    /// <summary>
    /// Gets a value indicating whether the current request may use the read cache.
    /// Authenticated users always see the live data (including unpublished drafts).
    /// </summary>
    /// <returns><c>true</c> when the cache can be used for this request.</returns>
    private bool CanUseCache()
    {
        return this.User.Identity == null || !this.User.Identity.IsAuthenticated;
    }

    /// <summary>
    /// Gets the view model of a single blog entry, using the read cache when allowed.
    /// </summary>
    /// <param name="id">The permalink of the entry.</param>
    /// <returns>The view model, or <c>null</c> when the entry does not exist or is not publicly visible.</returns>
    private async Task<EntryViewModel?> GetEntryViewModelAsync(string id)
    {
        if (this.CanUseCache())
        {
            // A null result (unknown permalink) is cached as well (negative caching).
            return await this.cacheService.GetOrCreateVersionedAsync(
                CacheKeys.BlogEntryVersion,
                version => CacheKeys.BlogEntry(version, id),
                this.cacheOptions.EntryTimeToLive,
                this.cacheOptions.NotFoundTimeToLive,
                () => this.LoadEntryViewModelAsync(id),
                this.cacheOptions,
                this.Request.HttpContext.RequestAborted);
        }

        return await this.LoadEntryViewModelAsync(id);
    }

    /// <summary>
    /// Loads the view model of a single blog entry from the database.
    /// </summary>
    /// <param name="id">The permalink of the entry.</param>
    /// <returns>The view model, or <c>null</c> when the entry does not exist or is not publicly visible.</returns>
    private async Task<EntryViewModel?> LoadEntryViewModelAsync(string id)
    {
        var entry = await this.GetByPermalink(id);

        if (entry == null)
        {
            return null;
        }

        return new EntryViewModel()
        {
            BlogEntry = entry,
            RelatedBlogEntries = await this.GetRelatedBlogEntries(entry)
        };
    }

    /// <summary>
    /// Returns the <see cref="BlogEntry"/> with the given header.
    /// </summary>
    /// <param name="header">The header.</param>
    /// <returns>
    /// The <see cref="BlogEntry"/> with the given header.
    /// </returns>
    private async Task<BlogEntry?> GetByPermalink(string header)
    {
        var entry = await this.unitOfWork.BlogEntries
            .AsNoTracking()
            .Include(b => b.Tags!)
            .ThenInclude(b => b.Tag)
            .Include(b => b.BlogEntryFiles)
            .Where(e => (e.Visible && e.PublishDate <= DateTimeOffset.UtcNow)
                || (this.User.Identity != null && this.User.Identity.IsAuthenticated))
            .SingleOrDefaultAsync(e => e.Permalink.Equals(header));

        if (entry != null)
        {
            entry.BlogEntryComments = await this.unitOfWork.BlogEntryComments
                .AsNoTracking()
                .Where(b => b.BlogEntryId == entry.Id)
                .OrderByDescending(b => b.CreatedOn)
                .ToListAsync();
        }

        return entry;
    }

    /// <summary>
    /// Returns related <see cref="BlogEntry">BlogEntries</see>.
    /// </summary>
    /// <param name="entry">The <see cref="BlogEntry"/>.</param>
    /// <returns>
    /// The related <see cref="BlogEntry">BlogEntries</see>.
    /// </returns>
    private async Task<List<BlogEntry>> GetRelatedBlogEntries(BlogEntry entry)
    {
        var tagIds = entry.Tags!.Select(t => t.TagId).ToList();

        var query = await this.unitOfWork.BlogEntries
            .AsNoTracking()
            .Where(e => e.Visible && e.PublishDate <= DateTimeOffset.UtcNow && e.Id != entry.Id)
            .Where(e => e.Tags!.Any(t => tagIds.Contains(t.TagId)))
            .OrderByDescending(e => e.Tags!.Count(t => tagIds.Contains(t.TagId)))
            .ThenByDescending(e => e.CreatedOn)
            .Take(3)
            .ToListAsync();

        return query;
    }

    /// <summary>
    /// The cached payload of a blog entry list page. It replaces <see cref="IndexViewModel"/>
    /// because <see cref="Paging{T}"/> holds a typed paging object that only exists per request.
    /// </summary>
    private sealed class CachedIndexPage
    {
        /// <summary>
        /// Gets or sets the entries of the current page.
        /// </summary>
        public List<BlogEntry> Entries { get; set; } = [];

        /// <summary>
        /// Gets or sets the total number of matching entries.
        /// </summary>
        public int TotalNumberOfItems { get; set; }

        /// <summary>
        /// Gets or sets all tags shown in the sidebar.
        /// </summary>
        public List<Tag> Tags { get; set; } = [];

        /// <summary>
        /// Gets or sets the most visited entries.
        /// </summary>
        public List<BlogEntry> PopularBlogEntries { get; set; } = [];

        /// <summary>
        /// Creates the paged result for the current request's paging settings.
        /// </summary>
        /// <param name="paging">The paging settings of the request.</param>
        /// <returns>The paged result.</returns>
        public PagedResult<BlogEntry> CreatePagedResult(Paging<BlogEntry> paging)
        {
            return new PagedResult<BlogEntry>(this.Entries, this.TotalNumberOfItems, paging);
        }
    }

    private class StringWriterWithEncoding : StringWriter
    {
        private readonly Encoding encoding;

        public StringWriterWithEncoding(Encoding encoding)
        {
            this.encoding = encoding;
        }

        public override Encoding Encoding
        {
            get { return this.encoding; }
        }
    }
}
