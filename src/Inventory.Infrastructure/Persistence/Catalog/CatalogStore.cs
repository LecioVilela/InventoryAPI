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
        bool outOfStock = false)
    {
        var query = ReadEntries(Entries(ownerId, kind));
        if (outOfStock)
        {
            query = query.Where(row => row.Entry.Quantity == 0);
        }

        if (isActive is bool active)
        {
            query = query.Where(row => row.IsActive == active);
        }

        var items = await Describe(query.OrderBy(row => row.Entry.NormalizedName).ThenBy(row => row.Entry.Id)
            .Skip((page - 1) * PageSize).Take(PageSize + 1)).ToListAsync(token);
        return new(items.Take(PageSize).ToArray(), page, page < MaxPage && items.Count > PageSize);
    }

    public async Task<CatalogSummary> SummarizeAsync(Guid ownerId, CatalogKind kind, CancellationToken token)
    {
        var counts = await ReadEntries(Entries(ownerId, kind)).GroupBy(row => new
            {
                Available = row.IsActive,
                OutOfStock = kind == CatalogKind.Product && row.Entry.Quantity == 0
            })
            .Select(group => new { group.Key.Available, group.Key.OutOfStock, Count = group.Count() })
            .ToListAsync(token);

        return new(counts.Where(count => count.Available).Sum(count => count.Count),
            counts.Where(count => !count.Available).Sum(count => count.Count),
            counts.Where(count => count.OutOfStock).Sum(count => count.Count));
    }

    public Task<CatalogItem?> FindAsync(Guid ownerId, CatalogKind kind, Guid id, CancellationToken token) =>
        Describe(ReadEntries(Entries(ownerId, kind).Where(entry => entry.Id == id))).SingleOrDefaultAsync(token);

    public async Task<CatalogWrite> CreateAsync(Guid ownerId, CatalogKind kind, string name, string? presentation,
        Guid? categoryId, CancellationToken token)
    {
        if (!await OwnsCategoryAsync(ownerId, categoryId, token))
        {
            return new(CatalogWriteStatus.InvalidCategory);
        }

        var entry = new CatalogEntry(ownerId, kind, name, presentation, categoryId);
        database.Add(entry);
        return await SaveAsync(entry, token);
    }

    public Task<CatalogWrite> EditAsync(Guid ownerId, CatalogKind kind, Guid id, Guid version, string name,
        string? presentation, Guid? categoryId, CancellationToken token) =>
        UpdateAsync(ownerId, kind, id, version, entry => entry.Edit(name, presentation, categoryId), categoryId, token);

    public Task<CatalogWrite> SetStatusAsync(Guid ownerId, CatalogKind kind, Guid id, Guid version, bool isActive,
        CancellationToken token) =>
        UpdateAsync(ownerId, kind, id, version, entry => entry.SetStatus(isActive), null, token);

    private IQueryable<CatalogEntry> Entries(Guid ownerId, CatalogKind kind) =>
        database.Set<CatalogEntry>().Where(entry => entry.OwnerId == ownerId && entry.Kind == kind);

    private IQueryable<CatalogReadRow> ReadEntries(IQueryable<CatalogEntry> entries) =>
        from entry in entries
        join category in database.Set<Category>()
            on new { entry.CategoryId, entry.OwnerId } equals new { CategoryId = (Guid?)category.Id, category.OwnerId }
            into categories
        from category in categories.DefaultIfEmpty()
        select new CatalogReadRow
        {
            Entry = entry,
            CategoryName = category == null ? null : category.Name,
            IsActive = entry.IsActive && (entry.Kind != CatalogKind.Product
                || (entry.Quantity > 0 && (category == null || category.IsActive))),
            IsBlockedByCategory = entry.Kind == CatalogKind.Product && category != null && !category.IsActive
        };

    private static IQueryable<CatalogItem> Describe(IQueryable<CatalogReadRow> rows) =>
        rows.Select(row => new CatalogItem(row.Entry.Id, row.Entry.Name, row.Entry.Presentation, row.Entry.CategoryId,
            row.CategoryName, row.IsActive, row.Entry.Version, row.Entry.Quantity,
            row.Entry.Kind == CatalogKind.Product && !row.Entry.IsActive, row.IsBlockedByCategory));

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

        return new(CatalogWriteStatus.Saved, await FindAsync(entry.OwnerId, entry.Kind, entry.Id, token));
    }

    private sealed class CatalogReadRow
    {
        public required CatalogEntry Entry { get; init; }
        public string? CategoryName { get; init; }
        public bool IsActive { get; init; }
        public bool IsBlockedByCategory { get; init; }
    }
}

public sealed record CatalogItem(Guid Id, string Name, string? Presentation, Guid? CategoryId,
    string? CategoryName, bool IsActive, Guid Version, int Quantity, bool IsManuallyBlocked, bool IsBlockedByCategory);
public sealed record CatalogPage(IReadOnlyList<CatalogItem> Items, int Page, bool HasNextPage);
public sealed record CatalogSummary(int ActiveCount, int InactiveCount, int OutOfStockCount);
public enum CatalogWriteStatus { Saved, NotFound, Changed, DuplicateName, InvalidCategory }
public sealed record CatalogWrite(CatalogWriteStatus Status, CatalogItem? Item = null);
