# Products, Stock and Suppliers

All routes require the authenticated owner's Bearer token. Data is scoped by the subject of that token. Lists accept `page` (starting at 1) and optional `isActive`, and return `items`, `page` and `hasNextPage`. Each `/summary` returns `activeCount` and `inactiveCount` across all pages for that owner. Products and Suppliers support the same optional `search` term on the list and its summary. Counts apply to all matching names before the status filter.

| Route | Operations |
| --- | --- |
| `/api/products` | List, create and get products, edit their details and change their status. `search` matches a literal substring of the product name, case-insensitively. |
| `/api/suppliers` | The same catalog operations, using the supplier name. |
| `/api/stock` | List products with their physical unit quantities. Use `outOfStock=true` for zero balances or `lowStock=true` for positive available balances at or below their configured minimum. |
| `/api/stock/summary` | Count active, inactive, zero-balance and low-stock products across the owner's complete inventory. |
| `/api/stock/recent-movements` | Return the owner's latest three additions or removals, with product ID, current name, signed unit change and timestamp. |
| `/api/stock/movements` | Return recorded additions, removals and adjustments with current product name and before/after balances. Results are ordered newest first and paged with a cursor. |

For Products and Suppliers, `POST` accepts `name` (1–80 characters, unique within each owner and module). Products also accept nullable `presentation` (for example, `10 mL`) and `categoryId`. A linked category must belong to the caller. Use `PUT /{id}` to edit and `PATCH /{id}/status` with `{ "isActive": false }` to deactivate. Both updates require `If-Match` with the current quoted `version` from the list, or the ETag from `GET /{id}`. A stale version returns 412.

Products also accept nullable `minimumQuantity` (a nonnegative integer) and `supplierId`. A newly linked supplier must be active and owned by the caller; an existing link remains valid if that supplier is later deactivated. For compatibility with older clients, omitting either new field on `PUT` preserves its current value; send explicit `null` to clear it. Existing products start without a minimum or supplier.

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

Use the product's current `version`. `amount` is required. `Add` and `Remove` take a positive unit quantity. `Adjust` sets the physical quantity and accepts an explicit zero. A successful write returns 204. Retrying the same movement with the same operation ID does not apply it twice. Concurrent updates with stale versions return 412. Insufficient stock, a removal or a downward adjustment on a manually blocked product returns 409. The optional `reason` (up to 160 characters) and `department` (up to 80 characters) are part of the recorded movement and must remain the same on retry.

For product history, include the same optional `productId` on every page. For history, request `/api/stock/movements` and pass both `nextRecordedAt` as `before` and `nextId` as `beforeId` to fetch the next page. Null cursor values mean there are no more pages. The history contains only movements that were actually recorded; product names are their current names.

Products and Stock report `isActive: true` when the product has a positive balance, has no manual block and has no inactive category. A new or depleted product with zero units is inactive. The product status write controls the manual block, exposed as `isManuallyBlocked`. An inactive category is reported separately as `isBlockedByCategory` and prevents outgoing stock, including downward adjustments. Stock entries can still increase the physical balance. Reactivating the category restores availability when the product has a positive balance and its manual block is clear.

By default, stock filters and counts use effective availability. `outOfStockCount` counts all zero-balance products. `lowStockCount` excludes zero balances, manually blocked products and products blocked by inactive categories. On both `/api/stock?lowStock=true` and `/api/stock/summary`, add `includeUnavailableInLowStock=true` to include manually blocked products and inactive categories in low-stock alerts. Only positive balances at or below a configured minimum qualify. This option preserves availability counts and all restrictions on withdrawals. Filters are intersected when supplied together. Supplier status is independent of product quantity and category status.

## Local database setup

The InventoryAPI development profile applies reviewed local migrations before serving requests. The PostgreSQL test fixture uses a separate migration connection for `inventory_test`. From the repository root, validate the test database first and then launch the API.

```sh
./scripts/test-postgres.sh
dotnet run --project src/Inventory.API --launch-profile InventoryAPI
```

See [PostgreSQL setup](postgresql.md) for connection names, review requirements and recovery.

## Catálogos públicos de produtos

Na tela **Products**, digite o nome ou código e toque em **Search public catalogs**. Em **New product**, o campo aceita o mesmo texto e o leitor preenche o código. Revise os dados, selecione uma categoria ativa e confirme em **Save product**. O produto é criado com saldo zero.

A consulta por GTIN verifica primeiro o inventário selecionado, depois o [UPCitemdb](https://www.upcitemdb.com/wp/docs/main/development/plan/) e, quando necessário, o [Open Food Facts](https://openfoodfacts.github.io/documentation/docs/Product-Opener/api/). A busca por nome consulta ambos, remove duplicatas por GTIN e retorna até dez opções. As consultas de leitura não exigem conta nem token. Em uma implantação, configure o contato do app em `ProductCatalog:ContactEmail` para identificar o cliente ao Open Food Facts. Os dados desse catálogo são licenciados sob ODbL.
