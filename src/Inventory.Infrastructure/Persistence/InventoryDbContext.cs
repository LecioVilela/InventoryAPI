using Microsoft.EntityFrameworkCore;

namespace Inventory.Infrastructure.Persistence;

public sealed class InventoryDbContext(DbContextOptions<InventoryDbContext> options) : DbContext(options)
{
    public Guid? ActorId { get; set; }

    public void Audit(Guid owner, Guid target, string action, string details)
    {
        Add(new Inventory.Domain.Catalog.InventoryEvent { OwnerId = owner, ActorId = ActorId ?? owner,
            TargetId = target, Id = Guid.CreateVersion7(), Action = action, Details = details });
    }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.HasDefaultSchema("inventory");
        modelBuilder.ApplyConfigurationsFromAssembly(typeof(InventoryDbContext).Assembly);
    }
}
