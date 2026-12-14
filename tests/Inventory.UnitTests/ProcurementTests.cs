using Inventory.Domain.Catalog;
using NUnit.Framework;

namespace Inventory.UnitTests;

public sealed class ProcurementTests
{
    [TestCase(5,10,50,0,45)]
    [TestCase(8,20,100,30,62)]
    [TestCase(0,15,80,0,80)]
    [TestCase(10,10,50,50,0)]
    [TestCase(11,10,50,0,0)]
    public void SuggestsOnlyShortfall(int balance,int minimum,int maximum,int pending,int expected)
    {
        var policy = new ItemPolicy { Maximum = maximum };
        Assert.That(policy.Suggest(balance, minimum, pending, 0), Is.EqualTo(expected));
    }

    [Test]
    public void AverageCostUsesPreviousBalance()
    {
        var policy = new ItemPolicy { Cost = 10 };
        policy.Receive(5, 15, 20);
        Assert.That(policy.Cost, Is.EqualTo(17.5m));
    }

    [Test]
    public void ReceiptRequiresOrderAndCannotExceedRemainder()
    {
        var order = new Purchase { Requested = 10 };
        Assert.That(order.Receive(1), Is.False);
        foreach (var state in new[] { "PendingApproval", "Approved", "Ordered" })
            Assert.That(order.Transition(state), Is.True);
        Assert.That(order.Receive(7), Is.True);
        Assert.That(order.State, Is.EqualTo("PartiallyReceived"));
        Assert.That(order.Receive(4), Is.False);
        Assert.That(order.Receive(3), Is.True);
        Assert.That(order.State, Is.EqualTo("Received"));
        Assert.That(order.Transition("Cancelled"), Is.False);
    }
}
