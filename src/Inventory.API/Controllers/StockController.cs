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
[Route("api/stock")]
public sealed class StockController(CatalogStore catalog, StockStore stock) : ControllerBase
{
    private Guid OwnerId => HttpContext?.Items["WorkspaceOwner"] is Guid owner ? owner : Guid.Parse(User.FindFirstValue(InventoryJwt.SubjectClaim)!);

    [HttpGet]
    public async Task<ActionResult<CatalogPage>> List(CancellationToken token,
        [FromQuery, Range(1, CatalogStore.MaxPage)] int page = 1, [FromQuery] bool? isActive = null,
        [FromQuery] bool outOfStock = false, [FromQuery] bool lowStock = false,
        [FromQuery] bool includeUnavailableInLowStock = false) =>
        Ok(await catalog.ListAsync(OwnerId, CatalogKind.Product, isActive, page, token, outOfStock,
            lowStock: lowStock, includeUnavailableInLowStock: includeUnavailableInLowStock));

    [HttpGet("summary")]
    public async Task<ActionResult<CatalogSummary>> Summary(CancellationToken token,
        [FromQuery] bool includeUnavailableInLowStock = false) =>
        Ok(await catalog.SummarizeAsync(OwnerId, CatalogKind.Product, token, includeUnavailableInLowStock));

    [HttpGet("recent-movements")]
    public async Task<ActionResult<IReadOnlyList<RecentStockMovement>>> RecentMovements(CancellationToken token) =>
        Ok(await stock.ListRecentAsync(OwnerId, token));

    [HttpGet("movements")]
    [EndpointSummary("List the caller's stock movements")]
    public async Task<ActionResult<StockMovementPage>> Movements(CancellationToken token,
        [FromQuery] DateTimeOffset? before = null, [FromQuery] Guid? beforeId = null,
        [FromQuery] Guid? productId = null)
    {
        if (productId == Guid.Empty)
        {
            ModelState.AddModelError("productId", "Select a valid product.");
            return ValidationProblem();
        }

        if (before.HasValue != beforeId.HasValue || beforeId == Guid.Empty)
        {
            ModelState.AddModelError("cursor", "Send both cursor values returned by the previous page.");
            return ValidationProblem();
        }

        return Ok(await stock.ListMovementsAsync(OwnerId, before, beforeId, productId, token));
    }

    [HttpPost("{id:guid}/movements")]
    public async Task<IActionResult> Move(Guid id, StockRequest request, CancellationToken token)
    {
        if (request.OperationId == Guid.Empty || request.Version == Guid.Empty
            || !Enum.TryParse<StockOperation>(request.Operation, true, out var operation)
            || !operation.ToString().Equals(request.Operation, StringComparison.OrdinalIgnoreCase)
            || request.Amount is not int amount || amount < 0 || (amount == 0 && operation != StockOperation.Adjust))
        {
            ModelState.AddModelError("movement", "Send a movement ID, version, Add/Remove/Adjust and a valid quantity.");
            return ValidationProblem();
        }

        if (request.Reason?.Contains('\0') == true || request.Department?.Contains('\0') == true
            || request.Purpose is not (null or "Discard" or "Return in" or "Return to supplier" or "Convert units")
            || request.Purpose is "Discard" or "Return to supplier" && operation != StockOperation.Remove
            || request.Purpose == "Return in" && operation != StockOperation.Add) return BadRequest();
        if (operation == StockOperation.Adjust && HttpContext.Items["WorkspaceRole"] is "Operator") return Forbid();
        var result = await stock.MoveAsync(OwnerId, id, request.OperationId, request.Version, operation, amount, token, request.Reason?.Trim(), string.IsNullOrWhiteSpace(request.Department) ? null : request.Department.Trim(), Guid.Parse(User.FindFirstValue(InventoryJwt.SubjectClaim)!),request.Purpose);
        return result switch
        {
            StockResult.Saved => NoContent(),
            StockResult.NotFound => Problem(statusCode: 404, title: "Product not found."),
            StockResult.Changed => Problem(statusCode: 412, title: "Stock changed. Refresh and try again."),
            StockResult.Blocked => Problem(statusCode: 409, title: "Outgoing stock is blocked while the product is inactive."),
            StockResult.BlockedByCategory => Problem(statusCode: 409, title: "Outgoing stock is blocked while the category is inactive."),
            StockResult.InsufficientStock => Problem(statusCode: 409, title: "Insufficient stock."),
            StockResult.OperationIdInUse => Problem(statusCode: 409, title: "This movement ID is already in use."),
            _ => Problem(statusCode: 400, title: "Invalid stock quantity.")
        };
    }
}
