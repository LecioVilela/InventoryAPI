using Inventory.Application.Categories;
using Inventory.Domain.Categories;
using NUnit.Framework;

namespace Inventory.UnitTests;

[TestFixture]
public sealed class CategoryPagingTests
{
    [TestCase(CategoryService.MaxPage - 1, true)]
    [TestCase(CategoryService.MaxPage, false)]
    public async Task Next_page_is_only_advertised_when_it_is_within_the_supported_range(int page, bool expected)
    {
        var result = await new CategoryService(new PagingStore()).ListAsync(
            Guid.NewGuid(), null, page, 1, CancellationToken.None);

        Assert.That(result.Items, Has.Count.EqualTo(1));
        Assert.That(result.HasNextPage, Is.EqualTo(expected));
    }

    private sealed class PagingStore : ICategoryStore
    {
        public Task<IReadOnlyList<CategoryItem>> ListAsync(Guid ownerId, bool? isActive, int offset, int limit,
            CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<CategoryItem>>(
                new CategoryItem[] { new(Guid.NewGuid(), "First", true), new(Guid.NewGuid(), "Second", true) }
                    .Take(limit).ToArray());

        public Task<bool> TryAddAsync(Category category, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<Category?> FindAsync(Guid ownerId, Guid id, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<CategoryWriteStatus> TryUpdateAsync(Category category, Guid expectedVersion,
            CancellationToken cancellationToken) => throw new NotSupportedException();
    }
}
