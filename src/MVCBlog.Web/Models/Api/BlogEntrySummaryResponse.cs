namespace MVCBlog.Web.Models.Api;

/// <summary>
/// A blog entry without its full content, as returned in lists.
/// </summary>
public record BlogEntrySummaryResponse(
    Guid Id,
    string Header,
    string Permalink,
    string ShortContent,
    DateTimeOffset PublishDate,
    DateTimeOffset UpdateDate,
    int Visits,
    string? AuthorName,
    IReadOnlyList<string> Tags,
    string Url);
