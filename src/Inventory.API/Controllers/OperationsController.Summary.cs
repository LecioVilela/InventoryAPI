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
    [HttpGet("search")]
    public async Task<IActionResult> Search([FromQuery,Required,StringLength(80)] string term,CancellationToken token)
    {
        if (term.Contains('\0')) return BadRequest();
        var q = term.Trim().ToUpperInvariant();
        var barcodes = ProductGtin.SearchValues(q);
        var matches = await (from entry in db.Set<CatalogEntry>()
            join i in db.Set<ItemPolicy>() on new { entry.OwnerId,ProductId = entry.Id } equals new { i.OwnerId,i.ProductId } into policies
            from policy in policies.DefaultIfEmpty()
            where entry.OwnerId == Owner && (entry.NormalizedName.Contains(q) || policy.Sku == q || barcodes.Contains(policy.Barcode!))
            orderby entry.NormalizedName
            select new { entry.Id,entry.Name,kind = entry.Kind == CatalogKind.Supplier ? "Supplier"
                : policy != null && policy.Supply ? "Supply" : "Product",entry.Quantity }).Take(25).ToListAsync(token);
        var categories = await db.Set<Inventory.Domain.Categories.Category>()
            .Where(c => c.OwnerId == Owner && c.NormalizedName.Contains(q)).OrderBy(c => c.NormalizedName)
            .Select(c => new { c.Id,c.Name,kind = "Category",Quantity = 0 }).Take(25).ToListAsync(token);
        return Ok(matches.Concat(categories));
    }

    [HttpGet("summary")]
    public async Task<IActionResult> Summary(CancellationToken token,[Range(1,365)] int days = 30)
    {
        var now = DateTimeOffset.UtcNow;
        var month = new DateTimeOffset(now.Year,now.Month,1,0,0,0,TimeSpan.Zero);
        var today = DateOnly.FromDateTime(now.UtcDateTime);
        var deadline = today.AddDays(days);
        var policies = db.Set<ItemPolicy>().Where(x => x.OwnerId == Owner);
        var supplies = await policies.CountAsync(x => x.Supply,token);
        var products = await Products.CountAsync(token) - supplies;
        var lots = Positions.Where(x => x.Quantity > 0 && x.Expires != null);
        var expired = await lots.CountAsync(x => x.Expires < today,token);
        var expiring = await lots.CountAsync(x => x.Expires >= today && x.Expires <= deadline,token);
        var pending = await Orders.Where(x => x.State != "Received" && x.State != "Cancelled")
            .Select(x => x.GroupId).Distinct().CountAsync(token);
        var money = new List<object>();
        if (Financial)
        {
            var values = await (from i in policies join p in Products on i.ProductId equals p.Id
                group new { i.Cost,p.Quantity,i.Supply } by i.Currency into g
                select new { Currency = g.Key, Value = g.Sum(x => x.Cost * x.Quantity),
                    Supplies = g.Sum(x => x.Supply ? x.Cost * x.Quantity : 0m) }).ToListAsync(token);
            var activity = await (from movement in db.Set<StockMovement>()
                join audit in db.Set<InventoryEvent>() on new { movement.OwnerId,movement.Id } equals new { audit.OwnerId,audit.Id }
                where movement.OwnerId == Owner && movement.Currency != null && movement.RecordedAt >= month && movement.UnitCost != null
                select new { movement.Currency,movement.Operation,movement.Amount,movement.UnitCost,audit.Action })
                .GroupBy(x => x.Currency)
                .Select(g => new { Currency = g.Key,
                    Purchases = g.Sum(x => x.Operation == StockOperation.Add && x.Action == "Receive"
                        ? x.Amount * x.UnitCost!.Value : 0m),
                    Losses = g.Sum(x => x.Operation == StockOperation.Remove && x.Action == "Discard"
                        ? x.Amount * x.UnitCost!.Value : 0m),
                    Consumption = g.Sum(x => x.Operation == StockOperation.Remove &&
                        x.Action == "Consume" ? x.Amount * x.UnitCost!.Value : 0m)
                }).ToListAsync(token);
            foreach (var row in values)
            {
                var a = activity.SingleOrDefault(x => x.Currency == row.Currency);
                money.Add(new { row.Currency,row.Value,row.Supplies,purchases = a?.Purchases ?? 0m,
                    losses = a?.Losses ?? 0m,consumption = a?.Consumption ?? 0m });
            }
        }
        var unpriced = Financial ? await Products.CountAsync(p => p.Quantity > 0 && !policies.Any(x => x.ProductId == p.Id),token) : 0;
        return Ok(new { products,supplies,expired,expiring,pending,money,unpriced });
    }
}
