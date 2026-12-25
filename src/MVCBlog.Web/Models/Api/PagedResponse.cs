namespace MVCBlog.Web.Models.Api;

/// <summary>
/// One page of a list result.
/// </summary>
public record PagedResponse<T>(IReadOnlyList<T> Items, int Total, int Page, int PageSize);
