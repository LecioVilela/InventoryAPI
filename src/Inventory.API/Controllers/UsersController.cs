using System.ComponentModel.DataAnnotations;
using System.Security.Claims;
using System.Text.Json.Serialization;
using Flunt.Validations;
using Inventory.API.Authentication;
using Inventory.Application.Users;
using Inventory.Domain.Users;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace Inventory.API.Controllers;

[ApiController]
[Route("api/users")]
public sealed class UsersController(UserAccounts accounts, InventoryJwt jwt) : ControllerBase
{
    [AllowAnonymous]
    [EnableRateLimiting("credentials")]
    [HttpPost]
    [EndpointSummary("Register a user")]
    [EndpointDescription("Returns no content for both a new account and an already registered email.")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest, "application/problem+json")]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status429TooManyRequests, "application/problem+json")]
    public async Task<IActionResult> Register(RegistrationRequest request, CancellationToken cancellationToken)
    {
        ValidateEmail(request.Email);
        if (!InventoryUser.IsValidUsername(request.Username))
        {
            ModelState.AddModelError("username", "Username must contain only letters and single spaces between words.");
        }
        if (!ModelState.IsValid)
        {
            return ValidationProblem();
        }

        await accounts.RegisterAsync(request.Username, request.Email, request.Password, cancellationToken);
        return NoContent();
    }

    [AllowAnonymous]
    [EnableRateLimiting("credentials")]
    [HttpPut("login")]
    [EndpointSummary("Sign in")]
    [EndpointDescription("Returns a short-lived access token for valid credentials.")]
    [ProducesResponseType<LoginResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest, "application/problem+json")]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status401Unauthorized, "application/problem+json")]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status429TooManyRequests, "application/problem+json")]
    public async Task<ActionResult<LoginResponse>> Login(LoginRequest request, CancellationToken cancellationToken)
    {
        ValidateEmail(request.Email);
        if (!ModelState.IsValid)
        {
            return ValidationProblem();
        }

        var userId = await accounts.AuthenticateAsync(request.Email, request.Password, cancellationToken);
        if (userId is not { } id)
        {
            Response.Headers.WWWAuthenticate = "Bearer";
            return Problem(statusCode: StatusCodes.Status401Unauthorized, title: "Invalid credentials.");
        }

        Response.Headers.CacheControl = "no-store";
        return Ok(new LoginResponse(jwt.Issue(id)));
    }

    [Authorize]
    [HttpGet("me")]
    [EndpointSummary("Get the authenticated user identifier and name")]
    [ProducesResponseType<CurrentUserResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status401Unauthorized, "application/problem+json")]
    public async Task<ActionResult<CurrentUserResponse>> Me(CancellationToken cancellationToken)
    {
        var id = Guid.Parse(User.FindFirstValue(InventoryJwt.SubjectClaim)!);
        var userName = await accounts.GetUserNameAsync(id, cancellationToken);
        if (userName is null)
        {
            Response.Headers.WWWAuthenticate = "Bearer";
            return Problem(statusCode: StatusCodes.Status401Unauthorized, title: "Invalid credentials.");
        }

        Response.Headers.CacheControl = "no-store";
        return Ok(new CurrentUserResponse(id, userName));
    }

    private void ValidateEmail(string email)
    {
        var validation = new Contract<UsersController>().Requires()
            .IsEmail(email.Trim(), "email", "Email is not valid.");
        foreach (var notification in validation.Notifications)
        {
            ModelState.AddModelError(notification.Key, notification.Message);
        }
    }
}

public sealed class RegistrationRequest
{
    public Guid? UserId { get; init; }

    [Required, StringLength(80, MinimumLength = 1)]
    public string Username { get; init; } = null!;

    [Required, StringLength(254, MinimumLength = 1)]
    public string Email { get; init; } = null!;

    [Required, StringLength(128, MinimumLength = 12), DataType(DataType.Password)]
    public string Password { get; init; } = null!;
}

public sealed class LoginRequest
{
    [Required, StringLength(254, MinimumLength = 1)]
    public string Email { get; init; } = null!;

    [Required, StringLength(128, MinimumLength = 1), DataType(DataType.Password)]
    public string Password { get; init; } = null!;
}

public sealed record LoginResponse([property: JsonPropertyName("AccessToken")] string AccessToken);
public sealed record CurrentUserResponse(Guid UserId, string UserName);
