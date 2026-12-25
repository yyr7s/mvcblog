using System.Security.Claims;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using MVCBlog.Data;
using MVCBlog.Web.Infrastructure.Security;
using MVCBlog.Web.Models.Api;

namespace MVCBlog.Web.Controllers.Api;

/// <summary>
/// Issues JWT access tokens for the Web API.
/// </summary>
[ApiController]
[Route("api/auth")]
public class AuthController : ControllerBase
{
    private readonly UserManager<User> userManager;

    private readonly SignInManager<User> signInManager;

    private readonly JwtTokenService tokenService;

    private readonly ILogger<AuthController> logger;

    public AuthController(
        UserManager<User> userManager,
        SignInManager<User> signInManager,
        JwtTokenService tokenService,
        ILogger<AuthController> logger)
    {
        this.userManager = userManager;
        this.signInManager = signInManager;
        this.tokenService = tokenService;
        this.logger = logger;
    }

    /// <summary>
    /// Exchanges a user name (or e-mail address) and password for a bearer token.
    /// </summary>
    /// <param name="request">The credentials.</param>
    /// <returns>A signed JWT access token.</returns>
    [HttpPost("token")]
    [AllowAnonymous]
    [ProducesResponseType(typeof(TokenResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status401Unauthorized)]
    public async Task<ActionResult<TokenResponse>> CreateToken(TokenRequest request)
    {
        var user = await this.userManager.FindByNameAsync(request.UserName)
            ?? await this.userManager.FindByEmailAsync(request.UserName);

        if (user is null)
        {
            this.logger.LogWarning("API token request failed: no user with name or e-mail {UserName}.", request.UserName);
            return this.InvalidCredentials();
        }

        var result = await this.signInManager.CheckPasswordSignInAsync(user, request.Password, lockoutOnFailure: true);

        if (!result.Succeeded)
        {
            this.logger.LogWarning(
                "API token request failed for user {UserName}. LockedOut={LockedOut}, NotAllowed={NotAllowed}.",
                request.UserName,
                result.IsLockedOut,
                result.IsNotAllowed);
            return this.InvalidCredentials();
        }

        var (accessToken, expiresAt) = this.tokenService.CreateToken(user);
        var expiresIn = (int)Math.Max(0, (expiresAt - DateTimeOffset.UtcNow).TotalSeconds);

        return this.Ok(new TokenResponse(accessToken, "Bearer", expiresIn, expiresAt));
    }

    /// <summary>
    /// Returns the profile of the user identified by the bearer token.
    /// </summary>
    /// <returns>The current user.</returns>
    [HttpGet("me")]
    [Authorize(AuthenticationSchemes = JwtBearerDefaults.AuthenticationScheme)]
    [ProducesResponseType(typeof(CurrentUserResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status401Unauthorized)]
    public async Task<ActionResult<CurrentUserResponse>> Me()
    {
        var userId = this.User.FindFirstValue(ClaimTypes.NameIdentifier);
        var user = userId is null ? null : await this.userManager.FindByIdAsync(userId);

        if (user is null)
        {
            return this.Problem(
                title: "Unauthorized",
                detail: "The access token does not belong to an existing user.",
                statusCode: StatusCodes.Status401Unauthorized);
        }

        return this.Ok(new CurrentUserResponse(user.Id, user.UserName!, user.Email, user.FirstName, user.LastName));
    }

    private ActionResult<TokenResponse> InvalidCredentials()
    {
        return this.Problem(
            title: "Invalid credentials",
            detail: "Invalid username or password.",
            statusCode: StatusCodes.Status401Unauthorized);
    }
}
