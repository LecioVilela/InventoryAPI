using Inventory.Application.Categories;
using Inventory.Domain.Categories;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Inventory.Infrastructure.Persistence.Categories;

internal sealed class PostgresCategoryStore(InventoryDbContext database) : ICategoryStore
{
    public async Task<bool> TryAddAsync(Category category, CancellationToken cancellationToken)
    {
        database.Set<Category>().Add(category);
        database.Audit(category.OwnerId,category.Id,"Category created",category.Name);
        try
        {
            await database.SaveChangesAsync(cancellationToken);
            return true;
        }
        catch (DbUpdateException exception) when (IsDuplicateName(exception.InnerException))
        {
            database.Entry(category).State = EntityState.Detached;
            return false;
        }
    }

    public Task<Category?> FindAsync(Guid ownerId, Guid id, CancellationToken cancellationToken) =>
        database.Set<Category>().AsNoTracking()
            .SingleOrDefaultAsync(category => category.OwnerId == ownerId && category.Id == id, cancellationToken);

    public async Task<IReadOnlyList<CategoryItem>> ListAsync(Guid ownerId, bool? isActive, int offset, int limit,
        CancellationToken cancellationToken)
    {
        var query = database.Set<Category>().AsNoTracking().Where(category => category.OwnerId == ownerId);
        if (isActive is { } active)
        {
            query = query.Where(category => category.IsActive == active);
        }

        return await query.OrderBy(category => category.NormalizedName).ThenBy(category => category.Id)
            .Skip(offset).Take(limit)
            .Select(category => new CategoryItem(category.Id, category.Name, category.IsActive))
            .ToListAsync(cancellationToken);
    }

    public async Task<CategorySummary> CountByStatusAsync(Guid ownerId, CancellationToken cancellationToken)
    {
        var counts = await database.Set<Category>().AsNoTracking()
            .Where(category => category.OwnerId == ownerId)
            .GroupBy(category => category.IsActive)
            .Select(group => new { IsActive = group.Key, Count = group.Count() })
            .ToListAsync(cancellationToken);

        return new(counts.FirstOrDefault(row => row.IsActive)?.Count ?? 0,
            counts.FirstOrDefault(row => !row.IsActive)?.Count ?? 0);
    }

    public async Task<CategoryWriteStatus> TryUpdateAsync(Category category, Guid expectedVersion,
        CancellationToken cancellationToken)
    {
        try
        {
            await using var tx = await database.Database.BeginTransactionAsync(cancellationToken);
            var updated = await database.Set<Category>()
                .Where(row => row.OwnerId == category.OwnerId && row.Id == category.Id && row.Version == expectedVersion)
                .ExecuteUpdateAsync(setters => setters
                    .SetProperty(row => row.Name, category.Name)
                    .SetProperty(row => row.NormalizedName, category.NormalizedName)
                    .SetProperty(row => row.IsActive, category.IsActive)
                    .SetProperty(row => row.Version, category.Version), cancellationToken);

            if (updated != 1) return CategoryWriteStatus.VersionMismatch;
            database.Audit(category.OwnerId,category.Id,"Category updated",System.Text.Json.JsonSerializer.Serialize(new {category.Name,category.IsActive}));
            await database.SaveChangesAsync(cancellationToken);
            await tx.CommitAsync(cancellationToken);
            return CategoryWriteStatus.Saved;
        }
        catch (PostgresException exception) when (IsDuplicateName(exception))
        {
            return CategoryWriteStatus.Conflict;
        }
    }

    private static bool IsDuplicateName(Exception? exception) =>
        exception is PostgresException
        {
            SqlState: PostgresErrorCodes.UniqueViolation,
            ConstraintName: CategoryConfiguration.UniqueOwnerNameIndex
        };
}
