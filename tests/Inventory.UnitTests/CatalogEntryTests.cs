using Inventory.Domain.Catalog;
using NUnit.Framework;

namespace Inventory.UnitTests;

[TestFixture]
public sealed class CatalogEntryTests
{
    [Test]
    public void ProductEditsKeepIdentityAndAdvanceVersion()
    {
        var ownerId = Guid.NewGuid();
        var categoryId = Guid.NewGuid();
        var product = new CatalogEntry(ownerId, CatalogKind.Product, " Vial ", "10 mL", categoryId);
        var id = product.Id;
        var version = product.Version;

        product.Edit(" New vial ", " 20 mL ", categoryId);

        Assert.That(product.Id, Is.EqualTo(id));
        Assert.That(product.OwnerId, Is.EqualTo(ownerId));
        Assert.That(product.CategoryId, Is.EqualTo(categoryId));
        Assert.That(product.Name, Is.EqualTo("New vial"));
        Assert.That(product.NormalizedName, Is.EqualTo("NEW VIAL"));
        Assert.That(product.Presentation, Is.EqualTo("20 mL"));
        Assert.That(product.Version, Is.Not.EqualTo(version));
        Assert.That(product.IsActive, Is.True);
    }
}
