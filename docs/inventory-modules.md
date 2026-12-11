# Products, Stock and Suppliers

All routes require the authenticated owner's Bearer token. Data is scoped by the subject of that token. Lists accept `page` (starting at 1) and optional `isActive`, and return `items`, `page` and `hasNextPage`. Each `/summary` returns `activeCount` and `inactiveCount` across all pages for that owner.

| Route | Operations |
| --- | --- |
| `/api/products` | List, create and get products, edit their details and change their status. |
| `/api/suppliers` | The same catalog operations, using the supplier name. |
| `/api/stock` | List products with their physical unit quantities. Add `outOfStock=true` to list only zero balances. |
| `/api/stock/summary` | Count active, inactive and zero-balance products across the owner's complete inventory. |
| `/api/stock/recent-movements` | Return the owner's latest three additions or removals, with product ID, current name, signed unit change and timestamp. |

For Products and Suppliers, `POST` accepts `name` (1–80 characters, unique within each owner and module). Products also accept nullable `presentation` (for example, `10 mL`) and `categoryId`. A linked category must belong to the caller. Use `PUT /{id}` to edit and `PATCH /{id}/status` with `{ "isActive": false }` to deactivate. Both updates require `If-Match` with the current quoted `version` from the list, or the ETag from `GET /{id}`. A stale version returns 412.

## Stock movements

Send `POST /api/stock/{productId}/movements` with:

```json
{
  "operationId": "a166648b-a805-4e1a-a674-ed19ad9bc498",
  "version": "eacc546a-2a2a-4621-84d1-b1c123def43a",
  "operation": "Add",
  "amount": 10
}
```

Use the product's current `version`. `Add` and `Remove` take a positive unit quantity. `Adjust` sets the physical quantity and accepts zero. A successful write returns 204. Retrying the same movement with the same operation ID does not apply it twice. Concurrent updates with stale versions return 412. Insufficient stock or removal from an inactive product returns 409.

Products and Stock report `isActive: true` when the product has a positive balance, has no manual block and has no inactive category. A new or depleted product with zero units is inactive. The product status write controls the manual block, exposed as `isManuallyBlocked`. An inactive category is reported separately as `isBlockedByCategory` and prevents outgoing stock, including downward adjustments. Stock entries can still increase the physical balance. Reactivating the category restores availability when the product has a positive balance and its manual block is clear.

Stock filters and counts use effective availability. `outOfStockCount` counts all zero-balance products. The `outOfStock` list filter and `isActive` are intersected when both are supplied. Supplier status is independent of product quantity and category status.

## Local database setup

The API does not apply schema migrations on startup. From the repository root, use the already configured isolated test migrator and runtime roles:

```sh
dotnet tool restore
dotnet build InventoryAPI.slnx
dotnet ef database update CreateCatalogAndStock --no-build \
  --project src/Inventory.Infrastructure --startup-project src/Inventory.API -- --inventory-test
INVENTORY_POSTGRES_TESTS=1 dotnet test tests/Inventory.IntegrationTests --no-build --filter TestCategory=PostgreSQL
```

The migration is additive and creates the catalog and movement tables. Apply it to `inventory_dev` only after reviewing the test result and approving the development destination:

```sh
dotnet ef database update CreateCatalogAndStock --no-build \
  --project src/Inventory.Infrastructure --startup-project src/Inventory.API
dotnet run --no-build --project src/Inventory.API --launch-profile InventoryAPI
```

The new modules require this schema and API version. See [PostgreSQL setup](postgresql.md) for role and connection configuration.
