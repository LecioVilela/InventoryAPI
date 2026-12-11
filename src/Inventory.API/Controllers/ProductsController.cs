using Inventory.Domain.Catalog;
using Inventory.Infrastructure.Persistence.Catalog;
using Microsoft.AspNetCore.Mvc;

namespace Inventory.API.Controllers;

[Route("api/products")]
public sealed class ProductsController(CatalogStore store) : CatalogController(store, CatalogKind.Product);
