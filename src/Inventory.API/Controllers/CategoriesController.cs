using System.ComponentModel.DataAnnotations;
using System.Security.Claims;
using Flunt.Validations;
using Inventory.API.Authentication;
using Inventory.Application.Categories;
using Inventory.Domain.Categories;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Inventory.API.Controllers;

[ApiController]
[Authorize]
[Route("api/categories")]
public sealed class CategoriesController(CategoryService categories) : ControllerBase
{
    [HttpPost]
    [EndpointSummary("Create a private category")]
    [EndpointDescription("Creates an active category. Names are unique per authenticated user.")]
    [ProducesResponseType<CategoryItem>(StatusCodes.Status201Created)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest, "application/problem+json")]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status401Unauthorized, "application/problem+json")]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict, "application/problem+json")]
    public async Task<ActionResult<CategoryItem>> Create(CategoryNameRequest request, CancellationToken cancellationToken)
    {
        if (ValidateName(request.Name) is { } error)
        {
            return error;
        }

        var result = await categories.CreateAsync(OwnerId, request.Name, cancellationToken);
        if (result.Details is not { } details)
        {
            return DuplicateName();
        }

        SetEntityTag(details);
        return CreatedAtAction(nameof(Get), new { id = details.Item.Id }, details.Item);
    }

    [HttpGet]
    [EndpointSummary("List the caller's categories")]
    [EndpointDescription("Uses one-based pagination and sorts by normalized name and ID. Omit isActive to include both states.")]
    [ProducesResponseType<CategoryPage>(StatusCodes.Status200OK)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest, "application/problem+json")]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status401Unauthorized, "application/problem+json")]
    public async Task<ActionResult<CategoryPage>> List(CancellationToken cancellationToken,
        [FromQuery, Range(1, CategoryService.MaxPage)] int page = 1,
        [FromQuery, Range(1, CategoryService.MaxPageSize)] int pageSize = CategoryService.DefaultPageSize,
        [FromQuery] bool? isActive = null) =>
        Ok(await categories.ListAsync(OwnerId, isActive, page, pageSize, cancellationToken));

    [HttpGet("summary")]
    [EndpointSummary("Count the caller's categories by status")]
    [ProducesResponseType<CategorySummary>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status401Unauthorized, "application/problem+json")]
    public async Task<ActionResult<CategorySummary>> Summary(CancellationToken cancellationToken) =>
        Ok(await categories.GetSummaryAsync(OwnerId, cancellationToken));

    [HttpGet("{id:guid}")]
    [EndpointSummary("Get a private category")]
    [EndpointDescription("Returns the category and its current ETag for conditional writes.")]
    [ProducesResponseType<CategoryItem>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status401Unauthorized, "application/problem+json")]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound, "application/problem+json")]
    public async Task<ActionResult<CategoryItem>> Get(Guid id, CancellationToken cancellationToken)
    {
        var details = await categories.GetAsync(OwnerId, id, cancellationToken);
        return details is null ? CategoryNotFound() : CurrentCategory(details);
    }

    [HttpPut("{id:guid}")]
    [EndpointSummary("Rename a private category")]
    [EndpointDescription("Replaces the name. Send the current strong ETag in If-Match.")]
    [ProducesResponseType<CategoryItem>(StatusCodes.Status200OK)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest, "application/problem+json")]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status401Unauthorized, "application/problem+json")]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound, "application/problem+json")]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict, "application/problem+json")]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status412PreconditionFailed, "application/problem+json")]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status428PreconditionRequired, "application/problem+json")]
    public async Task<ActionResult<CategoryItem>> Rename(Guid id, CategoryNameRequest request,
        [FromHeader(Name = "If-Match")] string? ifMatch, CancellationToken cancellationToken)
    {
        if (ValidateName(request.Name) is { } validationError)
        {
            return validationError;
        }
        if (ReadVersion(ifMatch, out var version) is { } preconditionError)
        {
            return preconditionError;
        }

        return MutationResponse(await categories.RenameAsync(OwnerId, id, request.Name, version, cancellationToken));
    }

    [HttpPatch("{id:guid}/status")]
    [EndpointSummary("Set a private category's status")]
    [EndpointDescription("Sets isActive explicitly. Send the current strong ETag in If-Match.")]
    [ProducesResponseType<CategoryItem>(StatusCodes.Status200OK)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest, "application/problem+json")]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status401Unauthorized, "application/problem+json")]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound, "application/problem+json")]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status412PreconditionFailed, "application/problem+json")]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status428PreconditionRequired, "application/problem+json")]
    public async Task<ActionResult<CategoryItem>> SetStatus(Guid id, CategoryStatusRequest request,
        [FromHeader(Name = "If-Match")] string? ifMatch, CancellationToken cancellationToken)
    {
        if (ReadVersion(ifMatch, out var version) is { } error)
        {
            return error;
        }

        return MutationResponse(await categories.SetStatusAsync(OwnerId, id, request.IsActive, version, cancellationToken));
    }

    private Guid OwnerId => Guid.Parse(User.FindFirstValue(InventoryJwt.SubjectClaim)!);

    private ActionResult? ValidateName(string name)
    {
        var validation = new Contract<CategoriesController>().Requires()
            .IsTrue(Category.IsValidName(name), "name", "A nonblank category name of up to 80 characters is required.");
        foreach (var notification in validation.Notifications)
        {
            ModelState.AddModelError(notification.Key, notification.Message);
        }
        return ModelState.IsValid ? null : ValidationProblem();
    }

    private ActionResult? ReadVersion(string? ifMatch, out Guid version)
    {
        version = Guid.Empty;
        if (!Request.Headers.TryGetValue("If-Match", out var values))
        {
            Response.Headers.CacheControl = "no-store";
            return Problem(statusCode: StatusCodes.Status428PreconditionRequired, title: "If-Match is required.");
        }

        var tag = ifMatch.AsSpan().Trim();
        if (values.Count == 1 && tag.Length == 38 && tag[0] == '"' && tag[^1] == '"'
            && Guid.TryParseExact(tag[1..^1], "D", out version) && tag.SequenceEqual(EntityTag(version)))
        {
            return null;
        }

        ModelState.AddModelError("If-Match", "Send one strong ETag exactly as returned by the category endpoint.");
        return ValidationProblem();
    }

    private ActionResult<CategoryItem> MutationResponse(CategoryWriteResult result) => result.Status switch
    {
        CategoryWriteStatus.Saved => CurrentCategory(result.Details!),
        CategoryWriteStatus.NotFound => CategoryNotFound(),
        CategoryWriteStatus.Conflict => DuplicateName(),
        CategoryWriteStatus.VersionMismatch => Problem(statusCode: StatusCodes.Status412PreconditionFailed,
            title: "The category changed. Retrieve its current ETag and try again."),
        _ => throw new InvalidOperationException("Unexpected category write result.")
    };

    private ObjectResult CategoryNotFound() => Problem(statusCode: StatusCodes.Status404NotFound,
        title: "Category not found.");

    private ObjectResult DuplicateName() => Problem(statusCode: StatusCodes.Status409Conflict,
        title: "A category with this name already exists.");

    private OkObjectResult CurrentCategory(CategoryDetails details)
    {
        SetEntityTag(details);
        return Ok(details.Item);
    }

    private void SetEntityTag(CategoryDetails details) => Response.Headers.ETag = EntityTag(details.Version);
    private static string EntityTag(Guid version) => $"\"{version:D}\"";
}

public sealed class CategoryNameRequest
{
    [Required, StringLength(Category.MaxNameLength, MinimumLength = 1)]
    public string Name { get; init; } = null!;
}

public sealed class CategoryStatusRequest
{
    public required bool IsActive { get; init; }
}
