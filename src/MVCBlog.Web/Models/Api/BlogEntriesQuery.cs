using System.ComponentModel.DataAnnotations;

namespace MVCBlog.Web.Models.Api;

/// <summary>
/// Query parameters for the blog entry list endpoints.
/// </summary>
public class BlogEntriesQuery
{
    /// <summary>
    /// Gets or sets the 1-based page number.
    /// </summary>
    [Range(1, int.MaxValue)]
    public int Page { get; set; } = 1;

    /// <summary>
    /// Gets or sets the number of entries per page (1-50).
    /// </summary>
    [Range(1, 50)]
    public int PageSize { get; set; } = 10;

    /// <summary>
    /// Gets or sets an optional tag name filter.
    /// </summary>
    [StringLength(100)]
    public string? Tag { get; set; }

    /// <summary>
    /// Gets or sets an optional search term matched against the header.
    /// </summary>
    [StringLength(200)]
    public string? Search { get; set; }
}
