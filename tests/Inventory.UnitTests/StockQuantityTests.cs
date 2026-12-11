using Inventory.Domain.Catalog;
using NUnit.Framework;

namespace Inventory.UnitTests;

[TestFixture]
public sealed class StockQuantityTests
{
    [Test]
    public void InactiveProductKeepsUnitsAndRejectsOutgoingMovement()
    {
        var product = new CatalogEntry(Guid.NewGuid(), CatalogKind.Product, "Vial", "10 mL", null);
        Assert.That(product.MoveStock(StockOperation.Add, 10), Is.EqualTo(StockResult.Saved));
        product.SetStatus(false);

        Assert.That(product.MoveStock(StockOperation.Remove, 1), Is.EqualTo(StockResult.Blocked));
        Assert.That(product.Quantity, Is.EqualTo(10));
        product.SetStatus(true);
        Assert.That(product.MoveStock(StockOperation.Remove, 10), Is.EqualTo(StockResult.Saved));
        Assert.That(product.Quantity, Is.Zero);
        Assert.That(product.IsActive, Is.True);
    }

    [Test]
    public void AdjustAndMovementCannotProduceNegativeOrOverflowedQuantity()
    {
        var product = new CatalogEntry(Guid.NewGuid(), CatalogKind.Product, "Vial", null, null);
        Assert.That(product.MoveStock(StockOperation.Remove, 1), Is.EqualTo(StockResult.InsufficientStock));
        Assert.That(product.MoveStock(StockOperation.Adjust, int.MaxValue), Is.EqualTo(StockResult.Saved));
        Assert.That(product.MoveStock(StockOperation.Add, 1), Is.EqualTo(StockResult.InvalidQuantity));
        Assert.That(product.Quantity, Is.EqualTo(int.MaxValue));
        Assert.That(product.MoveStock(StockOperation.Adjust, 0), Is.EqualTo(StockResult.Saved));
        Assert.That(product.Quantity, Is.Zero);
    }
}
