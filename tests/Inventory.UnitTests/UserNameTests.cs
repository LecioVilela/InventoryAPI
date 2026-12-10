using Inventory.Domain.Users;
using NUnit.Framework;

namespace Inventory.UnitTests;

[TestFixture]
public sealed class UserNameTests
{
    [TestCase("demo")]
    [TestCase("Ana Silva")]
    [TestCase("Maria da Silva Souza")]
    public void Letters_with_single_spaces_between_words_are_valid(string name)
    {
        Assert.That(InventoryUser.IsValidUsername(name), Is.True);
        Assert.DoesNotThrow(() => InventoryUser.Create(Guid.NewGuid(), name, "EMAIL", "hash"));
    }

    [TestCase(null)]
    [TestCase("")]
    [TestCase("   ")]
    [TestCase("John3")]
    [TestCase("Jo.hn")]
    [TestCase("José")]
    [TestCase(" Ana")]
    [TestCase("Ana ")]
    [TestCase("Ana  Silva")]
    [TestCase("demo\0name")]
    [TestCase("Ana-Silva")]
    public void Other_names_are_rejected(string? name)
    {
        Assert.That(InventoryUser.IsValidUsername(name), Is.False);
        Assert.Throws<ArgumentException>(() => InventoryUser.Create(Guid.NewGuid(), name!, "EMAIL", "hash"));
    }

    [Test]
    public void Existing_rows_with_legacy_names_can_still_be_materialized()
    {
        Assert.DoesNotThrow(() => new InventoryUser(Guid.NewGuid(), "legacy.name_1", "EMAIL", "hash"));
    }

    [Test]
    public void A_name_longer_than_80_letters_is_rejected()
    {
        Assert.That(InventoryUser.IsValidUsername(new string('a', InventoryUser.MaxUsernameLength)), Is.True);
        Assert.That(InventoryUser.IsValidUsername(new string('a', InventoryUser.MaxUsernameLength + 1)), Is.False);
    }
}
