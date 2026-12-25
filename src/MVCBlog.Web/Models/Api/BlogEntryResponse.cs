namespace MVCBlog.Web.Models.Api;

/// <summary>
/// A complete blog entry as returned by the Web API.
/// </summary>
public record BlogEntryResponse(
    Guid Id,
    string Header,
    string Permalink,
    string ShortContent,
    string? Content,
    bool Visible,
    DateTimeOffset PublishDate,
    DateTimeOffset UpdateDate,
    DateTimeOffset CreatedOn,
    int Visits,
    string? AuthorId,
    string? AuthorName,
    IReadOnlyList<string> Tags,
    string Url);
