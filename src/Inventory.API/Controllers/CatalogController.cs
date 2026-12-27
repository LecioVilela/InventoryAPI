using System.ComponentModel.DataAnnotations;
using System.Security.Claims;
using Inventory.API.Authentication;
using Inventory.API.Contracts;
using Inventory.Domain.Catalog;
using Inventory.Infrastructure.Persistence.Catalog;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Inventory.API.Controllers;

[ApiController]
[Authorize]
public abstract class CatalogController(CatalogStore store, CatalogKind kind) : ControllerBase
{
    protected CatalogStore Store => store;

    protected Guid OwnerId => HttpContext?.Items["WorkspaceOwner"] is Guid owner ? owner : Guid.Parse(User.FindFirstValue(InventoryJwt.SubjectClaim)!);

    [HttpGet]
    public async Task<ActionResult<CatalogPage>> List(CancellationToken token,
        [FromQuery, Range(1, CatalogStore.MaxPage)] int page = 1, [FromQuery] bool? isActive = null,
        [FromQuery, StringLength(CatalogEntry.MaxTextLength)] string? search = null)
    {
        if (search?.Contains('\0') == true)
        {
            ModelState.AddModelError("search", "Enter a valid catalog name.");
            return ValidationProblem();
        }

        return Ok(await store.ListAsync(OwnerId, kind, isActive, page, token, search: search));
    }

    [HttpGet("summary")]
    public async Task<ActionResult<CatalogSummary>> Summary(CancellationToken token,
        [FromQuery, StringLength(CatalogEntry.MaxTextLength)] string? search = null)
    {
        if (search?.Contains('\0') == true)
        {
            ModelState.AddModelError("search", "Enter a valid catalog name.");
            return ValidationProblem();
        }

        return Ok(await store.SummarizeAsync(OwnerId, kind, token, search: search));
    }

    [HttpGet("{id:guid}")]
    public async Task<ActionResult<CatalogItem>> Get(Guid id, CancellationToken token) =>
        await store.FindAsync(OwnerId, kind, id, token) is { } item
            ? ItemResponse(item)
            : Problem(statusCode: 404, title: "Record not found.");

    [HttpPost]
    public async Task<ActionResult<CatalogItem>> Create(CatalogRequest request, CancellationToken token)
    {
        if (!ValidateDetails(request, out var productDetails))
        {
            return ValidationProblem();
        }

        var barcode = ProductGtin.Normalize(request.Barcode);
        if (request.Barcode is not null && (kind != CatalogKind.Product || barcode is null || request.CategoryId is null))
        {
            ModelState.AddModelError("barcode", "Select an active category and provide a valid product GTIN.");
            return ValidationProblem();
        }

        var result = await store.CreateAsync(OwnerId, kind, request.Name, request.Presentation, request.CategoryId, productDetails, token, barcode);
        if (result.Item is not { } item)
        {
            return WriteResponse(result);
        }

        Response.Headers.ETag = Tag(item.Version);
        return CreatedAtAction(nameof(Get), new { id = item.Id }, item);
    }

    [HttpPut("{id:guid}")]
    public async Task<ActionResult<CatalogItem>> Edit(Guid id, CatalogRequest request, CancellationToken token)
    {
        if (!ValidateDetails(request, out var productDetails))
        {
            return ValidationProblem();
        }
        if (request.Barcode is not null)
        {
            ModelState.AddModelError("barcode", "Edit barcodes in item settings.");
            return ValidationProblem();
        }
        if (ReadVersion(out var version) is { } error)
        {
            return error;
        }

        return WriteResponse(await store.EditAsync(OwnerId, kind, id, version, request.Name, request.Presentation,
            request.CategoryId, productDetails, token));
    }

    [HttpPatch("{id:guid}/status")]
    public async Task<ActionResult<CatalogItem>> SetStatus(Guid id, CategoryStatusRequest request, CancellationToken token)
    {
        if (ReadVersion(out var version) is { } error)
        {
            return error;
        }

        return WriteResponse(await store.SetStatusAsync(OwnerId, kind, id, version, request.IsActive, token));
    }

    private bool ValidateDetails(CatalogRequest request, out CatalogProductDetails productDetails)
    {
        if (!CatalogEntry.IsValidText(request.Name))
        {
            ModelState.AddModelError("name", "Enter a name of 1 to 80 characters.");
        }
        if (request.Presentation is not null && !CatalogEntry.IsValidText(request.Presentation))
        {
            ModelState.AddModelError("presentation", "Enter a presentation of 1 to 80 characters or leave it empty.");
        }
        if (kind == CatalogKind.Supplier && (request.Presentation is not null || request.CategoryId is not null))
        {
            ModelState.AddModelError("supplier", "Supplier records only accept a name.");
        }
        if (request.MinimumQuantity is int minimum && (minimum < 0 || kind != CatalogKind.Product))
        {
            ModelState.AddModelError("minimumQuantity", "Enter a nonnegative minimum for a product.");
        }
        if (request.SupplierId is Guid supplierId && (supplierId == Guid.Empty || kind != CatalogKind.Product))
        {
            ModelState.AddModelError("supplierId", "Select a valid supplier for a product.");
        }

        productDetails = new CatalogProductDetails(request.HasMinimumQuantity, request.MinimumQuantity,
            request.HasSupplierId, request.SupplierId);
        return ModelState.IsValid;
    }

    private ActionResult? ReadVersion(out Guid version)
    {
        version = Guid.Empty;
        if (!Request.Headers.TryGetValue("If-Match", out var values))
        {
            return Problem(statusCode: 428, title: "If-Match is required.");
        }

        var tag = values.ToString();
        if (tag.Length == 38 && Guid.TryParseExact(tag.AsSpan(1, 36), "D", out version) && tag == Tag(version))
        {
            return null;
        }

        ModelState.AddModelError("If-Match", "Send the current strong ETag.");
        return ValidationProblem();
    }

    private ActionResult<CatalogItem> WriteResponse(CatalogWrite result) => result.Status switch
    {
        CatalogWriteStatus.Saved => ItemResponse(result.Item!),
        CatalogWriteStatus.NotFound => Problem(statusCode: 404, title: "Record not found."),
        CatalogWriteStatus.Changed => Problem(statusCode: 412, title: "The record changed. Refresh and try again."),
        CatalogWriteStatus.DuplicateName => Problem(statusCode: 409, title: "A record with this name already exists."),
        CatalogWriteStatus.DuplicateBarcode => Problem(statusCode: 409, title: "A product with this barcode already exists."),
        CatalogWriteStatus.InvalidCategory => InvalidCategory(),
        CatalogWriteStatus.InvalidSupplier => InvalidSupplier(),
        _ => throw new InvalidOperationException("Unknown catalog write status.")
    };

    private ActionResult InvalidCategory()
    {
        ModelState.AddModelError("categoryId", "Select a category available to your account.");
        return ValidationProblem();
    }

    private ActionResult InvalidSupplier()
    {
        ModelState.AddModelError("supplierId", "Select an active supplier available to your account.");
        return ValidationProblem();
    }

    private OkObjectResult ItemResponse(CatalogItem item)
    {
        Response.Headers.ETag = Tag(item.Version);
        return Ok(item);
    }

    private static string Tag(Guid version) => $"\"{version:D}\"";
}
