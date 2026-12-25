using System.ComponentModel.DataAnnotations;

namespace MVCBlog.Web.Models.Api;

/// <summary>
/// Credentials used to request an access token.
/// </summary>
public class TokenRequest
{
    /// <summary>
    /// Gets or sets the user name or e-mail address.
    /// </summary>
    [Required]
    [StringLength(256)]
    public string UserName { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the password.
    /// </summary>
    [Required]
    [StringLength(256)]
    public string Password { get; set; } = string.Empty;
}
