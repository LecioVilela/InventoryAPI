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
using System.Text.Json;

public sealed partial class OperationsController
{
    public sealed record Component(Guid ProductId, int Units);
    public sealed record Kit(Guid OperationId, Guid Version, int Quantity, [Required,MinLength(1),MaxLength(50)] Component[] Parts);

    [HttpGet("kits/{id:guid}")]
    public async Task<IActionResult> Recipe(Guid id, CancellationToken token)
    {
        if (!Financial) return Forbid();
        var details = await db.Set<InventoryEvent>().Where(x => x.OwnerId == Owner && x.Action == "Assembly" && x.TargetId == id)
            .OrderByDescending(x => x.Recorded).Select(x => x.Details).FirstOrDefaultAsync(token);
        return Ok(details is null ? Array.Empty<Component>() : JsonSerializer.Deserialize<Kit>(details)!.Parts);
    }

    [HttpPost("kits/{id:guid}")]
    public async Task<IActionResult> Assemble(Guid id, Kit kit, CancellationToken token)
    {
        if (!Financial) return Forbid();
        if (kit.OperationId == Guid.Empty || kit.Quantity < 1 ||
            kit.Parts.Any(x => x == null || x.ProductId == id || x.Units < 1 || (long)x.Units * kit.Quantity > int.MaxValue) ||
            kit.Parts.Select(x => x.ProductId).Distinct().Count() != kit.Parts.Length) return BadRequest();
        var details = JsonSerializer.Serialize(kit);
        var previous = await db.Set<InventoryEvent>().FindAsync([Owner,kit.OperationId],token);
        if (previous is not null)
            return previous.TargetId == id && previous.Action == "Assembly" && previous.Details == details ? Ok() : Conflict();
        var ids = kit.Parts.Select(x => x.ProductId).Append(id).ToArray();
        var products = await Products.Where(x => ids.Contains(x.Id)).ToDictionaryAsync(x => x.Id,token);
        var policies = await db.Set<ItemPolicy>().Where(x => x.OwnerId == Owner && ids.Contains(x.ProductId))
            .ToDictionaryAsync(x => x.ProductId,token);
        if (products.Count != ids.Length || policies.Count != ids.Length ||
            policies.Values.Select(x => x.Currency).Distinct().Count() != 1) return BadRequest();
        var finished = products[id];
        if (finished.Version != kit.Version) return StatusCode(412);
        var allocated = await Positions.Where(x => ids.Contains(x.ProductId)).GroupBy(x => x.ProductId)
            .ToDictionaryAsync(g => g.Key,g => g.Sum(x => (long)x.Quantity),token);
        await using var tx = await db.Database.BeginTransactionAsync(token);
        decimal cost = 0;
        foreach (var part in kit.Parts.OrderBy(x => x.ProductId))
        {
            var product = products[part.ProductId];
            var policy = policies[part.ProductId];
            var before = product.Quantity;
            var units = part.Units * kit.Quantity;
            if (product.CategoryId is Guid category && !await db.Database.SqlQuery<bool>($"""
                SELECT is_active AS "Value" FROM inventory.categories
                WHERE id = {category} AND owner_id = {Owner} FOR SHARE
                """).SingleOrDefaultAsync(token)) return Conflict();
            if (before - units < allocated.GetValueOrDefault(product.Id)
                || product.MoveStock(StockOperation.Remove,units) != StockResult.Saved) return Conflict();
            cost += part.Units * policy.Cost;
            if (cost > 1000000000m) return BadRequest();
            db.Add(new StockMovement(Guid.CreateVersion7(),product,StockOperation.Remove,units,before,
                $"Kit {kit.OperationId}","Assembly",policy.Cost,policy.Currency,Actor));
        }
        var start = finished.Quantity;
        if (finished.MoveStock(StockOperation.Add,kit.Quantity) != StockResult.Saved) return Conflict();
        policies[id].Receive(start,kit.Quantity,cost);
        db.Add(new StockMovement(kit.OperationId,finished,StockOperation.Add,kit.Quantity,start,
            "Assembly",null,cost,policies[id].Currency,Actor));
        var result = await Commit("Assembly",id,token,kit.OperationId,details);
        if (result is OkObjectResult) await tx.CommitAsync(token);
        return result;
    }

    public sealed record Offer(Guid SupplierId,decimal Price,string Currency);

    [HttpPost("offers/{id:guid}")]
    public async Task<IActionResult> Quote(Guid id, Offer offer, CancellationToken token)
    {
        if (!Financial) return Forbid();
        if (offer.Price is < 0 or > 1000000000m || !await IsSupplier(offer.SupplierId,token)
            || !await db.Set<ItemPolicy>().AnyAsync(x => x.OwnerId == Owner && x.ProductId == id && x.Currency == offer.Currency,token))
            return BadRequest();
        return await Commit("Quote",id,token,details:JsonSerializer.Serialize(offer));
    }

    [HttpGet("offers/{id:guid}")]
    public async Task<IActionResult> Quotes(Guid id,CancellationToken token)
    {
        if (!Financial) return Forbid();
        var entries = await db.Set<InventoryEvent>().Where(x => x.OwnerId == Owner && x.Action == "Quote" && x.TargetId == id)
            .OrderByDescending(x => x.Recorded).Take(500).ToListAsync(token);
        var offers = entries.Select(x => new { offer = JsonSerializer.Deserialize<Offer>(x.Details)!, x.Recorded }).ToList();
        var ids = offers.Select(x => x.offer.SupplierId).Distinct().ToArray();
        var names = await db.Set<CatalogEntry>().Where(x => x.OwnerId == Owner && ids.Contains(x.Id))
            .ToDictionaryAsync(x => x.Id,x => x.Name,token);
        return Ok(offers.Select(x => new { supplier = names[x.offer.SupplierId], x.offer, x.Recorded }));
    }
}
