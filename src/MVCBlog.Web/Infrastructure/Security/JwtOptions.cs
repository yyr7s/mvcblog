namespace MVCBlog.Web.Infrastructure.Security;

/// <summary>
/// Settings used to issue and validate JWT access tokens for the Web API.
/// </summary>
public class JwtOptions
{
    public const string SectionName = "Jwt";

    /// <summary>
    /// Gets or sets the issuer (<c>iss</c> claim) of the issued tokens.
    /// </summary>
    public string Issuer { get; set; } = "MVCBlog";

    /// <summary>
    /// Gets or sets the audience (<c>aud</c> claim) of the issued tokens.
    /// </summary>
    public string Audience { get; set; } = "MVCBlog.Api";

    /// <summary>
    /// Gets or sets the HMAC-SHA256 signing key. It must be at least 32 bytes long.
    /// When it is empty an ephemeral key is generated at startup (tokens are then
    /// invalidated by a restart and cannot be shared between instances).
    /// </summary>
    public string Key { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the lifetime of an access token in minutes.
    /// </summary>
    public int ExpiresMinutes { get; set; } = 60;
}
