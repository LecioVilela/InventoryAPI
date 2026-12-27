using System.ComponentModel.DataAnnotations;
using System.Security.Claims;
using Inventory.API.Authentication;
using Inventory.Domain.Catalog;
using Inventory.Infrastructure.Persistence;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Inventory.API.Controllers;

[ApiController, Authorize, Route("api/operations")]
public sealed partial class OperationsController(InventoryDbContext db) : ControllerBase
{
    private Guid Actor => Guid.Parse(User.FindFirstValue(InventoryJwt.SubjectClaim)!);
    private Guid Owner => HttpContext.Items["WorkspaceOwner"] is Guid id ? id : Actor;
    private bool Financial => HttpContext.Items["WorkspaceRole"] is null or "Admin" or "Manager";
    private IQueryable<CatalogEntry> Products => db.Set<CatalogEntry>().Where(x => x.OwnerId == Owner && x.Kind == CatalogKind.Product);
    private IQueryable<Purchase> Orders => db.Set<Purchase>().Where(x => x.OwnerId == Owner);

    private async Task<IActionResult> Commit(string action, Guid target, CancellationToken token,
        Guid? operationId = null, string details = "")
    {
        var id = operationId ?? Guid.CreateVersion7();
        db.Add(new InventoryEvent { OwnerId = Owner, Id = id, ActorId = Actor, TargetId = target,
            Action = action, Details = details });
        try
        {
            await db.SaveChangesAsync(token);
            return Ok(new { id, target });
        }
        catch (DbUpdateConcurrencyException) { return StatusCode(412); }
        catch (DbUpdateException e) when (e.InnerException is PostgresException { SqlState: "23505" })
        {
            return Conflict(new { error = "Duplicate identifier, SKU, barcode or location. Refresh and retry." });
        }
    }

    [HttpGet("items")]
    public async Task<IActionResult> Items(CancellationToken token, bool? supply = null,
        [StringLength(80)] string? search = null, [Range(1,1000000)] int page = 1)
    {
        var query = from p in Products.AsNoTracking()
                    join i in db.Set<ItemPolicy>() on new { p.OwnerId, ProductId = p.Id } equals new { i.OwnerId, i.ProductId } into policies
                    from policy in policies.DefaultIfEmpty()
                    select new { p, policy };
        if (supply is true) query = query.Where(x => x.policy != null && x.policy.Supply);
        if (supply is false) query = query.Where(x => x.policy == null || !x.policy.Supply);
        if (!string.IsNullOrWhiteSpace(search))
        {
            var term = search.Trim().ToUpperInvariant();
            var barcodes = ProductGtin.SearchValues(term);
            if (Guid.TryParse(term,out var itemId)) query = query.Where(x => x.p.Id == itemId || barcodes.Contains(x.policy.Barcode!) || x.policy.Sku == term);
            else query = query.Where(x => x.p.NormalizedName.Contains(term) || x.policy.Sku == term || barcodes.Contains(x.policy.Barcode!));
        }
        var items = await query.OrderBy(x => x.p.NormalizedName).ThenBy(x => x.p.Id)
            .Skip((page - 1) * 50).Take(50).ToListAsync(token);
        var ids = items.Select(x => x.p.Id).ToArray();
        var pending = await Orders.Where(x => ids.Contains(x.ProductId) && x.State != "Cancelled" && x.State != "Received")
            .GroupBy(x => x.ProductId).ToDictionaryAsync(g => g.Key, g => g.Sum(x => (long)x.Requested - x.Received), token);
        var since = DateTimeOffset.UtcNow.AddDays(-30);
        var usage = await db.Set<StockMovement>().Where(x => x.OwnerId == Owner && ids.Contains(x.ProductId)
            && x.RecordedAt >= since && x.Operation == StockOperation.Remove)
            .GroupBy(x => x.ProductId).ToDictionaryAsync(g => g.Key, g => g.Sum(x => (long)x.Amount), token);
        var net = await db.Set<StockMovement>().Where(x => x.OwnerId == Owner && ids.Contains(x.ProductId) && x.RecordedAt >= since)
            .GroupBy(x => x.ProductId).ToDictionaryAsync(g => g.Key,g => g.Sum(x => (long)x.Quantity - x.PreviousQuantity),token);
        return Ok(items.Select(x =>
        {
            var p = x.p;
            var i = x.policy ?? new ItemPolicy { Version = Guid.Empty };
            var ordered = pending.GetValueOrDefault(p.Id);
            var daily = usage.GetValueOrDefault(p.Id) / 30m;
            var average = p.Quantity - net.GetValueOrDefault(p.Id) / 2m;
            return new { p.Id, p.Name, p.Version, p.Quantity, p.MinimumQuantity, p.SupplierId, p.CategoryId, p.IsActive,
                policyVersion = i.Version, i.Supply, i.Sku, i.Barcode, i.Unit, i.Maximum, i.Safety, i.LeadDays,
                i.MinimumOrder, i.Location, i.Currency, cost = Financial ? (decimal?)i.Cost : null,
                lastPrice = Financial ? i.LastPrice : null, pending = ordered, daily,
                turnover = average > 0 ? usage.GetValueOrDefault(p.Id) / average : (decimal?)null, forecast = decimal.Ceiling(daily * 30),
                suggested = i.Suggest(p.Quantity, p.MinimumQuantity, ordered, daily) };
        }).ToArray());
    }

    public sealed record PolicyInput(Guid Version, bool Supply, [StringLength(60)] string? Sku,
        [StringLength(80)] string? Barcode, [Required, StringLength(24)] string Unit,
        int Maximum, int Safety, int LeadDays, int MinimumOrder, decimal Cost,
        [Required, RegularExpression("[A-Z]{3}")] string Currency, [StringLength(100)] string? Location);

    [HttpPut("items/{id:guid}")]
    public async Task<IActionResult> ConfigureItem(Guid id, PolicyInput input, CancellationToken token)
    {
        if (!Financial) return Forbid();
        var product = await Products.SingleOrDefaultAsync(x => x.Id == id, token);
        if (product is null) return NotFound();
        if (input.Maximum < (product.MinimumQuantity ?? 0) || input.Safety < 0 || input.Safety > input.Maximum
            || input.LeadDays is < 0 or > 3650 || input.MinimumOrder < 0 || input.Cost is < 0 or > 1000000000m)
            return BadRequest();
        var barcode = Normalize(input.Barcode);
        if (ProductGtin.Normalize(barcode) is { } gtin)
        {
            var variants = ProductGtin.SearchValues(gtin);
            if (await db.Set<ItemPolicy>().AnyAsync(policy => policy.OwnerId == Owner && policy.ProductId != id
                && variants.Contains(policy.Barcode!), token))
            {
                return Conflict(new { error = "A product with this barcode already exists." });
            }
            barcode = gtin;
        }

        var policy = await db.Set<ItemPolicy>().FindAsync([Owner,id], token);
        if ((policy?.Version ?? Guid.Empty) != input.Version) return StatusCode(412);
        if (policy is null)
        {
            policy = new ItemPolicy { OwnerId = Owner, ProductId = id };
            db.Add(policy);
        }
        else if (policy.Currency != input.Currency && (product.Quantity > 0 || await Orders.AnyAsync(x => x.ProductId == id, token)))
            return Conflict();
        policy.Version = Guid.NewGuid();
        policy.Supply = input.Supply;
        policy.Sku = Normalize(input.Sku);
        policy.Barcode = barcode;
        policy.Unit = input.Unit.Trim();
        policy.Maximum = input.Maximum;
        policy.Safety = input.Safety;
        policy.LeadDays = input.LeadDays;
        policy.MinimumOrder = input.MinimumOrder;
        policy.Cost = input.Cost;
        policy.Currency = input.Currency;
        policy.Location = input.Location?.Trim();
        product.SetStatus(product.IsActive);
        return await Commit("Item configured", id, token);
    }

    private static string? Normalize(string? text) => string.IsNullOrWhiteSpace(text) ? null : text.Trim().ToUpperInvariant();

    [HttpGet("purchases")]
    public async Task<IActionResult> Purchases(CancellationToken token, [Range(1,1000000)] int page = 1)
    {
        if (!Financial) return Forbid();
        return Ok(await (from order in Orders join p in Products on order.ProductId equals p.Id
            join s in db.Set<CatalogEntry>() on order.SupplierId equals s.Id
            orderby order.Created descending, order.Id
            select new { order, product = p.Name, supplier = s.Name }).Skip((page - 1) * 50).Take(50).ToListAsync(token));
    }

    public sealed record Line(Guid ProductId, int Quantity, decimal Price, decimal Freight, decimal Discount);
    public sealed record Draft(Guid OperationId, Guid SupplierId, DateOnly? Expected,
        [StringLength(500)] string? Notes, [Required, MinLength(1), MaxLength(100)] Line[] Lines);

    [HttpPost("purchases")]
    public async Task<IActionResult> Create(Draft draft, CancellationToken token)
    {
        if (!Financial) return Forbid();
        if (draft.OperationId == Guid.Empty || draft.Lines.Any(x => x is null || x.Quantity <= 0
            || x.Price is < 0 or > 1000000000m || x.Freight is < 0 or > 1000000000m || x.Discount < 0
            || x.Discount > x.Quantity * x.Price + x.Freight)) return BadRequest();
        if (!await db.Set<CatalogEntry>().AnyAsync(x => x.OwnerId == Owner && x.Id == draft.SupplierId
            && x.Kind == CatalogKind.Supplier && x.IsActive, token)) return BadRequest();
        var ids = draft.Lines.Select(x => x.ProductId).ToArray();
        var policies = await db.Set<ItemPolicy>().Where(x => x.OwnerId == Owner && ids.Contains(x.ProductId)).ToListAsync(token);
        if (policies.Count != ids.Length || policies.Select(x => x.Currency).Distinct().Count() != 1) return BadRequest();
        foreach (var line in draft.Lines)
            db.Add(new Purchase { OwnerId = Owner, GroupId = draft.OperationId, ProductId = line.ProductId,
                SupplierId = draft.SupplierId, Expected = draft.Expected, Notes = draft.Notes, Price = line.Price,
                Freight = line.Freight, Discount = line.Discount, Requested = line.Quantity, Currency = policies[0].Currency });
        return await Commit("Draft", draft.OperationId, token, draft.OperationId);
    }

    public sealed record Change(Guid Version, Guid OperationId, [Required] string State, int Quantity = 0);

    [HttpPost("purchases/{id:guid}")]
    public async Task<IActionResult> ChangePurchase(Guid id, Change change, CancellationToken token)
    {
        if (!Financial) return Forbid();
        if (change.OperationId == Guid.Empty) return BadRequest();
        var previous = await db.Set<InventoryEvent>().FindAsync([Owner, change.OperationId], token);
        var details = $"{change.Version}/{change.Quantity}";
        if (previous != null)
            return previous.TargetId == id && previous.Action == change.State && previous.Details == details
                ? Ok(new { id = previous.Id, target = id }) : Conflict();
        var order = await Orders.SingleOrDefaultAsync(x => x.Id == id, token);
        if (order is null) return NotFound();
        if (order.Version != change.Version) return StatusCode(412);
        if (change.State == "Receive")
        {
            if (!order.Receive(change.Quantity)) return Conflict();
            var product = await Products.SingleAsync(x => x.Id == order.ProductId, token);
            var policy = await db.Set<ItemPolicy>().SingleAsync(x => x.OwnerId == Owner && x.ProductId == product.Id, token);
            if (policy.Currency != order.Currency) return Conflict();
            var before = product.Quantity;
            if (product.MoveStock(StockOperation.Add, change.Quantity) != StockResult.Saved) return Conflict();
            var price = order.Total / order.Requested;
            policy.Receive(before, change.Quantity, price);
            db.Add(new StockMovement(change.OperationId, product, StockOperation.Add, change.Quantity, before,
                $"Purchase {order.GroupId}", null, price, order.Currency, Actor));
        }
        else if (!order.Transition(change.State)) return Conflict();
        return await Commit(change.State, id, token, change.OperationId, details);
    }
}
