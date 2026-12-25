namespace MVCBlog.Web.Models.Api;

/// <summary>
/// The profile of the user identified by the bearer token.
/// </summary>
public record CurrentUserResponse(string Id, string UserName, string? Email, string FirstName, string LastName);
