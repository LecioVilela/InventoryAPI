using System.ComponentModel.DataAnnotations;
using Inventory.API.Integrations;
using Inventory.Domain.Catalog;
using Inventory.Infrastructure.Persistence.Catalog;
using Microsoft.AspNetCore.Mvc;

namespace Inventory.API.Controllers;

[Route("api/products")]
public sealed class ProductsController(CatalogStore store, PublicProductCatalog catalog) : CatalogController(store, CatalogKind.Product)
{
    [HttpGet("lookup")]
    public async Task<ActionResult<ProductLookupMatch[]>> Lookup([FromQuery, Required, StringLength(80)] string query, CancellationToken token)
    {
        if (HttpContext.Items["WorkspaceRole"] is "Viewer")
        {
            return Forbid();
        }

        var term = query.Trim();
        if (term.Length == 0 || term.Any(char.IsControl))
        {
            return BadRequest();
        }

        var gtin = ProductGtin.Normalize(term);
        if (gtin is not null)
        {
            var local = await Store.FindBarcodedProductsAsync(OwnerId, [term], token);
            if (local.TryGetValue(gtin, out var product))
            {
                return Ok(new[] { new ProductLookupMatch(product.Name, term, null, null, null, null, null, product.Id, null) });
            }
        }

        PublicCatalogProduct[] products;
        try
        {
            products = await catalog.SearchAsync(term, gtin, token);
        }
        catch (PublicCatalogException exception)
        {
            return Problem(statusCode: exception.StatusCode, title: exception.StatusCode switch
            {
                429 => "The catalog lookup limit was reached.",
                _ => "Public product catalogs are temporarily unavailable."
            });
        }

        if (products.Length == 0)
        {
            return Ok(Array.Empty<ProductLookupMatch>());
        }

        var categories = await Store.FindActiveCategorySuggestionsAsync(OwnerId,
            products.Select(product => product.SuggestedCategory).OfType<string>().Distinct().ToArray(), token);
        var existing = await Store.FindBarcodedProductsAsync(OwnerId, products.Select(product => product.Barcode), token);
        return Ok(products.Select(product =>
        {
            var category = product.SuggestedCategory is { } key ? categories.GetValueOrDefault(key) : null;
            var local = existing.GetValueOrDefault(ProductGtin.Normalize(product.Barcode)!);
            return new ProductLookupMatch(product.Name, product.Barcode, product.Brand, product.ProviderCategory, product.Source,
                category?.Id, category?.Name, local?.Id, product.PackageSize);
        }).ToArray());
    }

    public sealed record ProductLookupMatch(string Name, string Barcode, string? Brand, string? ProviderCategory, string? Source,
        Guid? CategoryId, string? CategoryName, Guid? ExistingProductId, string? PackageSize);
}
