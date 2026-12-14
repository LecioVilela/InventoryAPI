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

public sealed partial class OperationsController
{
    private IQueryable<StockPosition> Positions => db.Set<StockPosition>().Where(x => x.OwnerId == Owner);

    [HttpGet("positions")]
    public async Task<IActionResult> Locations(CancellationToken token, Guid? productId = null,
        [Range(0,3650)] int? days = null, [Range(1,1000000)] int page = 1)
    {
        var rows = Positions.Where(x => x.Quantity > 0);
        if (productId.HasValue) rows = rows.Where(x => x.ProductId == productId);
        if (days.HasValue)
        {
            var limit = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(days.Value);
            rows = rows.Where(x => x.Expires <= limit);
        }
        return Ok(await (from row in rows join p in Products on row.ProductId equals p.Id
            orderby row.Expires == null, row.Expires, row.Id
            select new { position = row, p.Name, p.Version, row.ProductId })
            .Skip((page - 1) * 50).Take(50).ToListAsync(token));
    }

    public sealed record Allocation(Guid ProductId, Guid Version, Guid OperationId, Guid? Source,
        [Required] string Action, [Range(1,int.MaxValue)] int Quantity,
        [StringLength(60)] string? Warehouse, [StringLength(60)] string? Bin,
        [StringLength(60)] string? Lot, DateOnly? Manufactured, DateOnly? Expires);

    [HttpPost("positions")]
    public async Task<IActionResult> Allocate(Allocation input, CancellationToken token)
    {
        if (!Financial) return Forbid();
        if (input.OperationId == Guid.Empty || input.Manufactured > input.Expires) return BadRequest();
        var p = await Products.SingleOrDefaultAsync(x => x.Id == input.ProductId, token);
        if (p is null) return NotFound();
        if (p.Version != input.Version) return StatusCode(412);
        var rows = Positions.Where(x => x.ProductId == p.Id);
        var amount = input.Quantity;
        var source = await rows.SingleOrDefaultAsync(x => x.Id == input.Source, token);
        if (input.Action == "Allocate")
        {
            if (input.Source.HasValue || await rows.SumAsync(x => (long)x.Quantity, token) + amount > p.Quantity)
                return Conflict();
        }
        else
        {
            if (source is null) return NotFound();
            if (input.Action == "Release")
            {
                if (amount > source.Reserved) return Conflict();
                source.Reserved -= amount;
            }
            else
            {
                if (amount > source.Quantity - source.Reserved) return Conflict();
                switch (input.Action)
                {
                    case "Reserve":
                        if (source.Expires < DateOnly.FromDateTime(DateTime.UtcNow)) return Conflict();
                        source.Reserved += amount;
                        break;
                    case "Transfer":
                    case "Unallocate":
                        source.Quantity -= amount;
                        break;
                    case "Discard":
                    case "Consume":
                        if (input.Action == "Consume" && source.Expires < DateOnly.FromDateTime(DateTime.UtcNow))
                            return Conflict();
                        await using (var tx = await db.Database.BeginTransactionAsync(token))
                        {
                            if (p.CategoryId is Guid category &&
                                !await db.Database.SqlQuery<bool>($"""
                                    SELECT is_active AS "Value" FROM inventory.categories
                                    WHERE id = {category} AND owner_id = {Owner} FOR SHARE
                                    """).SingleOrDefaultAsync(token)) return Conflict();
                            var before = p.Quantity;
                            if (p.MoveStock(StockOperation.Remove, amount) != StockResult.Saved) return Conflict();
                            source.Quantity -= amount;
                            source.Version = Guid.NewGuid();
                            var policy = await db.Set<ItemPolicy>().FindAsync([Owner,p.Id], token);
                            db.Add(new StockMovement(input.OperationId,p,StockOperation.Remove,amount,before,
                                input.Action + " " + source.Lot, null, policy?.Cost, policy?.Currency, Actor));
                            var result = await Commit(input.Action, p.Id, token, input.OperationId, source.Id.ToString());
                            if (result is OkObjectResult) await tx.CommitAsync(token);
                            return result;
                        }
                    default: return BadRequest();
                }
            }
            source.Version = Guid.NewGuid();
        }

        if (input.Action is "Allocate" or "Transfer")
        {
            var warehouse = Normalize(input.Warehouse);
            if (warehouse is null) return BadRequest();
            var bin = Normalize(input.Bin) ?? "";
            var lot = source?.Lot ?? Normalize(input.Lot) ?? "";
            var expiry = source is null ? input.Expires : source.Expires;
            var made = source is null ? input.Manufactured : source.Manufactured;
            var dest = await rows.SingleOrDefaultAsync(x => x.Warehouse == warehouse && x.Bin == bin && x.Lot == lot, token);
            if (dest is null)
            {
                dest = new StockPosition { OwnerId = Owner, ProductId = p.Id, Warehouse = warehouse,
                    Bin = bin, Lot = lot, Manufactured = made, Expires = expiry };
                db.Add(dest);
            }
            if (dest == source || dest.Expires != expiry || dest.Manufactured != made) return Conflict();
            dest.Quantity += amount;
            dest.Version = Guid.NewGuid();
        }
        // Serialize position changes against direct removals and stocktakes using the product token.
        p.SetStatus(p.IsActive);
        return await Commit(input.Action, p.Id, token, input.OperationId, System.Text.Json.JsonSerializer.Serialize(input));
    }

    public sealed record CountInput(Guid OperationId, Guid ProductId, Guid Version, [Range(0,int.MaxValue)] int? Count,
        [Required,StringLength(100)] string Reason);

    [HttpPost("counts")]
    public async Task<IActionResult> Count(CountInput input, CancellationToken token)
    {
        if (!Financial) return Forbid();
        if (input.OperationId == Guid.Empty || input.Count is null) return BadRequest();
        var p = await Products.SingleOrDefaultAsync(x => x.Id == input.ProductId, token);
        if (p is null) return NotFound();
        if (p.Version != input.Version) return StatusCode(412);
        return await Commit("Count", p.Id, token, input.OperationId, System.Text.Json.JsonSerializer.Serialize(input));
    }

    [HttpGet("counts")]
    public async Task<IActionResult> Counts(CancellationToken token)
    {
        if (!Financial) return Forbid();
        var events = db.Set<InventoryEvent>().Where(x => x.OwnerId == Owner);
        var rows = await (from e in events join p in Products on e.TargetId equals p.Id
            where e.Action == "Count" && !events.Any(a => a.TargetId == e.Id && a.Action == "Reviewed")
            orderby e.Recorded descending select new { e.Id, e.Details, p.Name, p.Quantity, p.Version }).Take(100).ToListAsync(token);
        return Ok(rows.Select(x => new { x.Id, x.Name, x.Quantity, x.Version,
            input = System.Text.Json.JsonSerializer.Deserialize<CountInput>(x.Details) }));
    }

    [HttpPost("counts/{id:guid}/{decision}")]
    public async Task<IActionResult> ReviewCount(Guid id, string decision, CancellationToken token)
    {
        if (!Financial) return Forbid();
        var entry = await db.Set<InventoryEvent>().FindAsync([Owner,id], token);
        if (entry?.Action != "Count" || decision is not ("Approve" or "Recount")) return BadRequest();
        var input = System.Text.Json.JsonSerializer.Deserialize<CountInput>(entry.Details)!;
        var p = await Products.SingleAsync(x => x.Id == input.ProductId, token);
        await using var tx = await db.Database.BeginTransactionAsync(token);
        if (await db.Set<InventoryEvent>().AnyAsync(x => x.OwnerId == Owner && x.TargetId == id && x.Action == "Reviewed", token))
            return Conflict();
        if (decision == "Approve")
        {
            if (p.Version != input.Version) return StatusCode(412);
            if (input.Count != p.Quantity)
            {
                var before = p.Quantity;
                if (input.Count < before && p.CategoryId is Guid category &&
                    !await db.Database.SqlQuery<bool>($"""
                        SELECT is_active AS "Value" FROM inventory.categories
                        WHERE id = {category} AND owner_id = {Owner} FOR SHARE
                        """).SingleOrDefaultAsync(token)) return Conflict();
                if (await Positions.Where(x => x.ProductId == p.Id).SumAsync(x => (long)x.Quantity, token) > input.Count
                    || p.MoveStock(StockOperation.Adjust, input.Count!.Value) != StockResult.Saved) return Conflict();
                var policy = await db.Set<ItemPolicy>().FindAsync([Owner,p.Id], token);
                db.Add(new StockMovement(id,p,StockOperation.Adjust,input.Count.Value,before,
                    "Count: " + input.Reason, null, policy?.Cost, policy?.Currency, Actor));
            }
        }
        p.SetStatus(p.IsActive);
        var result = await Commit("Reviewed", id, token, details: decision);
        if (result is OkObjectResult) await tx.CommitAsync(token);
        return result;
    }
}
