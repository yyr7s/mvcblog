namespace MVCBlog.Web.Models.Api;

/// <summary>
/// An issued JWT access token.
/// </summary>
public record TokenResponse(string AccessToken, string TokenType, int ExpiresIn, DateTimeOffset ExpiresAt);
