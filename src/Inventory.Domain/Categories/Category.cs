namespace Inventory.Domain.Categories;

public sealed class Category
{
    public const int MaxNameLength = 80;

    private Category()
    {
    }

    public Category(Guid ownerId, string name)
    {
        if (ownerId == Guid.Empty)
        {
            throw new ArgumentException("A category requires an owner.", nameof(ownerId));
        }
        Id = Guid.CreateVersion7();
        OwnerId = ownerId;
        IsActive = true;
        Rename(name);
    }

    public Guid Id { get; private set; }
    public Guid OwnerId { get; private set; }
    public string Name { get; private set; } = null!;
    public string NormalizedName { get; private set; } = null!;
    public bool IsActive { get; private set; }
    public Guid Version { get; private set; }

    public static bool IsValidName(string? name) =>
        name is { Length: <= MaxNameLength } && !string.IsNullOrWhiteSpace(name) && !name.Contains('\0');

    public void Rename(string name)
    {
        if (!IsValidName(name))
        {
            throw new ArgumentException("The category name is invalid.", nameof(name));
        }

        Name = name.Trim();
        NormalizedName = Name.ToUpperInvariant();
        Version = Guid.NewGuid();
    }

    public void SetStatus(bool isActive)
    {
        IsActive = isActive;
        Version = Guid.NewGuid();
    }
}
