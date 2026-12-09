using Inventory.Domain.Categories;
using NUnit.Framework;

namespace Inventory.UnitTests;

[TestFixture]
public sealed class CategoryTests
{
    [Test]
    public void Category_preserves_display_name_and_normalizes_name_within_the_owner()
    {
        var ownerId = Guid.NewGuid();
        var category = new Category(ownerId, "  Eletrônicos ");

        Assert.Multiple(() =>
        {
            Assert.That(category.OwnerId, Is.EqualTo(ownerId));
            Assert.That(category.Name, Is.EqualTo("Eletrônicos"));
            Assert.That(category.NormalizedName, Is.EqualTo("ELETRÔNICOS"));
            Assert.That(category.IsActive, Is.True);
            Assert.That(category.Id, Is.Not.EqualTo(Guid.Empty));
        });
    }

    [TestCase(null)]
    [TestCase("")]
    [TestCase("  ")]
    [TestCase("invalid\0name")]
    public void Category_rejects_blank_or_invalid_names(string? name)
    {
        Assert.Throws<ArgumentException>(() => new Category(Guid.NewGuid(), name!));
    }

    [Test]
    public void Maximum_name_length_is_allowed_and_longer_names_are_rejected()
    {
        Assert.DoesNotThrow(() => new Category(Guid.NewGuid(), new string('x', Category.MaxNameLength)));
        Assert.Throws<ArgumentException>(() => new Category(Guid.NewGuid(), new string('x', Category.MaxNameLength + 1)));
    }

    [Test]
    public void Rename_and_status_changes_rotate_the_version_without_changing_identity()
    {
        var ownerId = Guid.NewGuid();
        var category = new Category(ownerId, "Office");
        var id = category.Id;
        var original = category.Version;

        category.Rename("Furniture");
        var renamed = category.Version;
        category.SetStatus(false);

        Assert.Multiple(() =>
        {
            Assert.That(category.Id, Is.EqualTo(id));
            Assert.That(category.OwnerId, Is.EqualTo(ownerId));
            Assert.That(category.NormalizedName, Is.EqualTo("FURNITURE"));
            Assert.That(category.IsActive, Is.False);
            Assert.That(renamed, Is.Not.EqualTo(original));
            Assert.That(category.Version, Is.Not.EqualTo(renamed));
        });
    }
}
