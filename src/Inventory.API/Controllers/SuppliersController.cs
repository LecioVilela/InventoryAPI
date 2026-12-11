using Inventory.Domain.Catalog;
using Inventory.Infrastructure.Persistence.Catalog;
using Microsoft.AspNetCore.Mvc;

namespace Inventory.API.Controllers;

[Route("api/suppliers")]
public sealed class SuppliersController(CatalogStore store) : CatalogController(store, CatalogKind.Supplier);
