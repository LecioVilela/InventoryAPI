using Inventory.Domain.Catalog;
using Inventory.Domain.Categories;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Inventory.Infrastructure.Persistence.Catalog;

public sealed class CatalogStore(InventoryDbContext database)
{
    private const int PageSize = 20;
    public const int MaxPage = 10_000;

    public async Task<CatalogPage> ListAsync(Guid ownerId, CatalogKind kind, bool? isActive, int page, CancellationToken token,
        bool outOfStock = false, string? search = null, bool lowStock = false, bool includeUnavailableInLowStock = false)
    {
        var query = ReadEntries(SearchEntries(ownerId, kind, search));
        if (outOfStock)
        {
            query = query.Where(row => row.Entry.Quantity == 0);
        }
        if (kind == CatalogKind.Product && lowStock)
        {
            query = query.Where(row => row.IsLowStock && (includeUnavailableInLowStock || row.IsActive));
        }

        if (isActive is bool active)
        {
            query = query.Where(row => row.IsActive == active);
        }

        var items = await Describe(query.OrderBy(row => row.Entry.NormalizedName).ThenBy(row => row.Entry.Id)
            .Skip((page - 1) * PageSize).Take(PageSize + 1)).ToListAsync(token);
        return new(items.Take(PageSize).ToArray(), page, page < MaxPage && items.Count > PageSize);
    }

    public async Task<CatalogSummary> SummarizeAsync(Guid ownerId, CatalogKind kind, CancellationToken token,
        bool includeUnavailableInLowStock = false, string? search = null)
    {
        var counts = await ReadEntries(SearchEntries(ownerId, kind, search)).GroupBy(row => new
            {
                Available = row.IsActive,
                OutOfStock = kind == CatalogKind.Product && row.Entry.Quantity == 0,
                LowStock = kind == CatalogKind.Product && row.IsLowStock && (includeUnavailableInLowStock || row.IsActive)
            })
            .Select(group => new { group.Key.Available, group.Key.OutOfStock, group.Key.LowStock, Count = group.Count() })
            .ToListAsync(token);

        return new(counts.Where(count => count.Available).Sum(count => count.Count),
            counts.Where(count => !count.Available).Sum(count => count.Count),
            counts.Where(count => count.OutOfStock).Sum(count => count.Count),
            counts.Where(count => count.LowStock).Sum(count => count.Count));
    }

    public Task<CatalogItem?> FindAsync(Guid ownerId, CatalogKind kind, Guid id, CancellationToken token) =>
        Describe(ReadEntries(Entries(ownerId, kind).Where(entry => entry.Id == id))).SingleOrDefaultAsync(token);

    public async Task<Dictionary<string, BarcodedProduct>> FindBarcodedProductsAsync(Guid ownerId,
        IEnumerable<string> barcodes, CancellationToken token)
    {
        var variants = barcodes.SelectMany(ProductGtin.SearchValues).Distinct().ToArray();
        var rows = await database.Set<ItemPolicy>().Where(policy => policy.OwnerId == ownerId && policy.Barcode != null
                && variants.Contains(policy.Barcode))
            .Join(Entries(ownerId, CatalogKind.Product), policy => policy.ProductId, product => product.Id,
                (policy, product) => new { product.Id, product.Name, policy.Barcode })
            .OrderBy(product => product.Id)
            .Select(product => new BarcodedProduct(product.Id, product.Name, product.Barcode!)).ToListAsync(token);

        return rows.GroupBy(product => ProductGtin.Normalize(product.Barcode)!)
            .ToDictionary(group => group.Key, group => group.First());
    }

    public Task<Dictionary<string, Category>> FindActiveCategorySuggestionsAsync(Guid ownerId, string[] names, CancellationToken token) =>
        database.Set<Category>().AsNoTracking()
            .Where(category => category.OwnerId == ownerId && category.IsActive && names.Contains(category.NormalizedName))
            .ToDictionaryAsync(category => category.NormalizedName, token);

    public async Task<CatalogWrite> CreateAsync(Guid ownerId, CatalogKind kind, string name, string? presentation,
        Guid? categoryId, CatalogProductDetails productDetails, CancellationToken token, string? barcode = null)
    {
        if (!await OwnsCategoryAsync(ownerId, categoryId, token))
        {
            return new(CatalogWriteStatus.InvalidCategory);
        }

        await using var transaction = productDetails.SupplierId.HasValue || barcode is not null
            ? await database.Database.BeginTransactionAsync(token) : null;
        if (barcode is not null)
        {
            if (categoryId is not Guid activeCategoryId || !await database.Database.SqlQuery<bool>($"""
                SELECT is_active AS "Value" FROM inventory.categories
                WHERE id = {activeCategoryId} AND owner_id = {ownerId}
                FOR SHARE
                """).SingleOrDefaultAsync(token))
            {
                return new(CatalogWriteStatus.InvalidCategory);
            }

            if ((await FindBarcodedProductsAsync(ownerId, [barcode], token)).Count > 0)
            {
                return new(CatalogWriteStatus.DuplicateBarcode);
            }
        }

        if (productDetails.SupplierId is Guid supplierId && !await LockActiveSupplierAsync(ownerId, supplierId, token))
        {
            return new(CatalogWriteStatus.InvalidSupplier);
        }

        var entry = new CatalogEntry(ownerId, kind, name, presentation, categoryId);
        if (kind == CatalogKind.Product)
        {
            entry.SetProductDetails(productDetails.MinimumQuantity, productDetails.SupplierId);
        }
        database.Add(entry);
        if (barcode is not null)
        {
            database.Add(new ItemPolicy
            {
                OwnerId = ownerId,
                ProductId = entry.Id,
                Barcode = barcode,
                Maximum = productDetails.MinimumQuantity ?? 0
            });
        }
        var result = await SaveAsync(entry, token);
        if (result.Status == CatalogWriteStatus.Saved && transaction is not null)
        {
            await transaction.CommitAsync(token);
        }
        return result;
    }

    public async Task<CatalogWrite> EditAsync(Guid ownerId, CatalogKind kind, Guid id, Guid version, string name,
        string? presentation, Guid? categoryId, CatalogProductDetails productDetails, CancellationToken token)
    {
        var entry = await Entries(ownerId, kind).SingleOrDefaultAsync(item => item.Id == id, token);
        if (entry is null) return new(CatalogWriteStatus.NotFound);
        if (entry.Version != version) return new(CatalogWriteStatus.Changed);
        if (!await OwnsCategoryAsync(ownerId, categoryId, token)) return new(CatalogWriteStatus.InvalidCategory);

        var supplierId = productDetails.HasSupplierId ? productDetails.SupplierId : entry.SupplierId;
        var isNewSupplier = supplierId.HasValue && supplierId != entry.SupplierId;
        await using var transaction = isNewSupplier ? await database.Database.BeginTransactionAsync(token) : null;
        if (isNewSupplier && !await LockActiveSupplierAsync(ownerId, supplierId!.Value, token))
        {
            return new(CatalogWriteStatus.InvalidSupplier);
        }

        entry.Edit(name, presentation, categoryId);
        if (kind == CatalogKind.Product)
        {
            entry.SetProductDetails(productDetails.HasMinimumQuantity ? productDetails.MinimumQuantity : entry.MinimumQuantity,
                supplierId);
        }

        var result = await SaveAsync(entry, token);
        if (result.Status == CatalogWriteStatus.Saved && transaction is not null)
        {
            await transaction.CommitAsync(token);
        }
        return result;
    }

    public Task<CatalogWrite> SetStatusAsync(Guid ownerId, CatalogKind kind, Guid id, Guid version, bool isActive,
        CancellationToken token) =>
        UpdateAsync(ownerId, kind, id, version, entry => entry.SetStatus(isActive), null, token);

    private IQueryable<CatalogEntry> Entries(Guid ownerId, CatalogKind kind) =>
        database.Set<CatalogEntry>().Where(entry => entry.OwnerId == ownerId && entry.Kind == kind);

    private IQueryable<CatalogEntry> SearchEntries(Guid ownerId, CatalogKind kind, string? search)
    {
        var entries = Entries(ownerId, kind);
        if (string.IsNullOrWhiteSpace(search)) return entries;
        var normalized = search.Trim().ToUpperInvariant();
        return entries.Where(entry => entry.NormalizedName.Contains(normalized));
    }

    private IQueryable<CatalogReadRow> ReadEntries(IQueryable<CatalogEntry> entries) =>
        from entry in entries
        join category in database.Set<Category>()
            on new { entry.CategoryId, entry.OwnerId } equals new { CategoryId = (Guid?)category.Id, category.OwnerId }
            into categories
        from category in categories.DefaultIfEmpty()
        join supplier in database.Set<CatalogEntry>().Where(candidate => candidate.Kind == CatalogKind.Supplier)
            on new { entry.SupplierId, entry.OwnerId } equals new { SupplierId = (Guid?)supplier.Id, supplier.OwnerId }
            into suppliers
        from supplier in suppliers.DefaultIfEmpty()
        select new CatalogReadRow
        {
            Entry = entry,
            CategoryName = category == null ? null : category.Name,
            SupplierName = supplier == null ? null : supplier.Name,
            IsLowStock = entry.Quantity > 0 && entry.MinimumQuantity != null && entry.Quantity <= entry.MinimumQuantity,
            IsActive = entry.IsActive && (entry.Kind != CatalogKind.Product
                || (entry.Quantity > 0 && (category == null || category.IsActive))),
            IsBlockedByCategory = entry.Kind == CatalogKind.Product && category != null && !category.IsActive
        };

    private static IQueryable<CatalogItem> Describe(IQueryable<CatalogReadRow> rows) =>
        rows.Select(row => new CatalogItem(row.Entry.Id, row.Entry.Name, row.Entry.Presentation, row.Entry.CategoryId,
            row.CategoryName, row.IsActive, row.Entry.Version, row.Entry.Quantity,
            row.Entry.Kind == CatalogKind.Product && !row.Entry.IsActive, row.IsBlockedByCategory,
            row.Entry.MinimumQuantity, row.Entry.SupplierId, row.SupplierName));

    private Task<bool> LockActiveSupplierAsync(Guid ownerId, Guid supplierId, CancellationToken token) =>
        database.Database.SqlQuery<bool>($"""
            SELECT is_active AS "Value" FROM inventory.catalog_entries
            WHERE id = {supplierId} AND owner_id = {ownerId} AND kind = {(int)CatalogKind.Supplier}
            FOR SHARE
            """).SingleOrDefaultAsync(token);

    private Task<bool> OwnsCategoryAsync(Guid ownerId, Guid? categoryId, CancellationToken token) =>
        categoryId is Guid id
            ? database.Set<Category>().AnyAsync(category => category.Id == id && category.OwnerId == ownerId, token)
            : Task.FromResult(true);

    private async Task<CatalogWrite> UpdateAsync(Guid ownerId, CatalogKind kind, Guid id, Guid version,
        Action<CatalogEntry> update, Guid? categoryId, CancellationToken token)
    {
        var entry = await Entries(ownerId, kind).SingleOrDefaultAsync(entry => entry.Id == id, token);
        if (entry is null)
        {
            return new(CatalogWriteStatus.NotFound);
        }

        if (entry.Version != version)
        {
            return new(CatalogWriteStatus.Changed);
        }

        if (!await OwnsCategoryAsync(ownerId, categoryId, token))
        {
            return new(CatalogWriteStatus.InvalidCategory);
        }

        update(entry);
        return await SaveAsync(entry, token);
    }

    private async Task<CatalogWrite> SaveAsync(CatalogEntry entry, CancellationToken token)
    {
        try
        {
            database.Audit(entry.OwnerId,entry.Id,entry.Kind + (database.Entry(entry).State == EntityState.Added ? " created" : " updated"),
                System.Text.Json.JsonSerializer.Serialize(new { entry.Name,entry.IsActive,entry.SupplierId,entry.CategoryId,entry.MinimumQuantity }));
            await database.SaveChangesAsync(token);
        }
        catch (DbUpdateConcurrencyException)
        {
            return new(CatalogWriteStatus.Changed);
        }
        catch (DbUpdateException exception) when (exception.InnerException is PostgresException
            { SqlState: PostgresErrorCodes.UniqueViolation, ConstraintName: CatalogEntryConfiguration.UniqueName })
        {
            return new(CatalogWriteStatus.DuplicateName);
        }

        catch (DbUpdateException exception) when (exception.InnerException is PostgresException
            { SqlState: PostgresErrorCodes.UniqueViolation, ConstraintName: "IX_item_policies_OwnerId_Barcode" })
        {
            return new(CatalogWriteStatus.DuplicateBarcode);
        }

        return new(CatalogWriteStatus.Saved, await FindAsync(entry.OwnerId, entry.Kind, entry.Id, token));
    }

    private sealed class CatalogReadRow
    {
        public required CatalogEntry Entry { get; init; }
        public string? CategoryName { get; init; }
        public string? SupplierName { get; init; }
        public bool IsActive { get; init; }
        public bool IsLowStock { get; init; }
        public bool IsBlockedByCategory { get; init; }
    }
}

public sealed record BarcodedProduct(Guid Id, string Name, string Barcode);
public sealed record CatalogItem(Guid Id, string Name, string? Presentation, Guid? CategoryId,
    string? CategoryName, bool IsActive, Guid Version, int Quantity, bool IsManuallyBlocked, bool IsBlockedByCategory,
    int? MinimumQuantity, Guid? SupplierId, string? SupplierName);
public sealed record CatalogProductDetails(bool HasMinimumQuantity, int? MinimumQuantity, bool HasSupplierId, Guid? SupplierId);
public sealed record CatalogPage(IReadOnlyList<CatalogItem> Items, int Page, bool HasNextPage);
public sealed record CatalogSummary(int ActiveCount, int InactiveCount, int OutOfStockCount, int LowStockCount);
public enum CatalogWriteStatus { Saved, NotFound, Changed, DuplicateName, DuplicateBarcode, InvalidCategory, InvalidSupplier }
public sealed record CatalogWrite(CatalogWriteStatus Status, CatalogItem? Item = null);
