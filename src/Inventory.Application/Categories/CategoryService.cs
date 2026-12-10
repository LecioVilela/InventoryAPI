using Inventory.Domain.Categories;

namespace Inventory.Application.Categories;

public sealed class CategoryService(ICategoryStore store)
{
    public const int DefaultPageSize = 20;
    public const int MaxPageSize = 100;
    public const int MaxPage = 10_000;

    public async Task<CategoryWriteResult> CreateAsync(Guid ownerId, string name, CancellationToken cancellationToken)
    {
        var category = new Category(ownerId, name);
        var saved = await store.TryAddAsync(category, cancellationToken);
        return saved
            ? new(CategoryWriteStatus.Saved, ToDetails(category))
            : new(CategoryWriteStatus.Conflict);
    }

    public async Task<CategoryDetails?> GetAsync(Guid ownerId, Guid id, CancellationToken cancellationToken)
    {
        var category = await store.FindAsync(ownerId, id, cancellationToken);
        return category is null ? null : ToDetails(category);
    }

    public async Task<CategoryPage> ListAsync(Guid ownerId, bool? isActive, int page, int pageSize,
        CancellationToken cancellationToken)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(page, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(page, MaxPage);
        ArgumentOutOfRangeException.ThrowIfLessThan(pageSize, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(pageSize, MaxPageSize);

        var items = await store.ListAsync(ownerId, isActive, (page - 1) * pageSize, pageSize + 1, cancellationToken);
        return new(items.Take(pageSize).ToArray(), page, pageSize, page < MaxPage && items.Count > pageSize);
    }

    public Task<CategorySummary> GetSummaryAsync(Guid ownerId, CancellationToken cancellationToken) =>
        store.CountByStatusAsync(ownerId, cancellationToken);

    public Task<CategoryWriteResult> RenameAsync(Guid ownerId, Guid id, string name, Guid expectedVersion,
        CancellationToken cancellationToken) =>
        UpdateAsync(ownerId, id, expectedVersion, category => category.Rename(name), cancellationToken);

    public Task<CategoryWriteResult> SetStatusAsync(Guid ownerId, Guid id, bool isActive, Guid expectedVersion,
        CancellationToken cancellationToken) =>
        UpdateAsync(ownerId, id, expectedVersion, category => category.SetStatus(isActive), cancellationToken);

    private async Task<CategoryWriteResult> UpdateAsync(Guid ownerId, Guid id, Guid expectedVersion,
        Action<Category> change, CancellationToken cancellationToken)
    {
        var category = await store.FindAsync(ownerId, id, cancellationToken);
        if (category is null)
        {
            return new(CategoryWriteStatus.NotFound);
        }
        if (category.Version != expectedVersion)
        {
            return new(CategoryWriteStatus.VersionMismatch);
        }

        change(category);
        var status = await store.TryUpdateAsync(category, expectedVersion, cancellationToken);
        return new(status, status == CategoryWriteStatus.Saved ? ToDetails(category) : null);
    }

    private static CategoryDetails ToDetails(Category category) =>
        new(new(category.Id, category.Name, category.IsActive), category.Version);
}

public interface ICategoryStore
{
    Task<bool> TryAddAsync(Category category, CancellationToken cancellationToken);
    Task<Category?> FindAsync(Guid ownerId, Guid id, CancellationToken cancellationToken);
    Task<IReadOnlyList<CategoryItem>> ListAsync(Guid ownerId, bool? isActive, int offset, int limit,
        CancellationToken cancellationToken);
    Task<CategoryWriteStatus> TryUpdateAsync(Category category, Guid expectedVersion, CancellationToken cancellationToken);
    Task<CategorySummary> CountByStatusAsync(Guid ownerId, CancellationToken cancellationToken);
}

public enum CategoryWriteStatus
{
    Saved,
    NotFound,
    Conflict,
    VersionMismatch
}

public sealed record CategoryWriteResult(CategoryWriteStatus Status, CategoryDetails? Details = null);
public sealed record CategoryDetails(CategoryItem Item, Guid Version);
public sealed record CategoryItem(Guid Id, string Name, bool IsActive);
public sealed record CategoryPage(IReadOnlyList<CategoryItem> Items, int Page, int PageSize, bool HasNextPage);

public sealed record CategorySummary(int ActiveCount, int InactiveCount);
