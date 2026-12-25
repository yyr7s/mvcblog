using System.ComponentModel.DataAnnotations;

namespace MVCBlog.Web.Models.Api;

/// <summary>
/// Data for creating or updating a blog entry through the Web API.
/// </summary>
public class BlogEntryRequest
{
    [Required]
    [StringLength(150)]
    public string Header { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the permalink. Ignored on create (derived from <see cref="Header"/>);
    /// on update an omitted value keeps the current permalink.
    /// </summary>
    [StringLength(160)]
    public string? Permalink { get; set; }

    [Required]
    [StringLength(1500)]
    public string ShortContent { get; set; } = string.Empty;

    public string? Content { get; set; }

    public bool Visible { get; set; }

    /// <summary>
    /// Gets or sets the publish date. Defaults to the current time on create;
    /// on update an omitted value keeps the current publish date.
    /// </summary>
    public DateTimeOffset? PublishDate { get; set; }

    public List<string> Tags { get; set; } = [];
}
