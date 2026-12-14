using Inventory.Domain.Catalog;
using Inventory.Domain.Users;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Inventory.Infrastructure.Persistence.Catalog;

internal sealed class OperationsConfiguration : IEntityTypeConfiguration<ItemPolicy>,
    IEntityTypeConfiguration<Purchase>, IEntityTypeConfiguration<InventoryEvent>,
    IEntityTypeConfiguration<SupplierProfile>, IEntityTypeConfiguration<Membership>,
    IEntityTypeConfiguration<StockPosition>
{
    public void Configure(EntityTypeBuilder<ItemPolicy> b)
    {
        b.ToTable("item_policies", t => t.HasCheckConstraint("ck_item_policy", """
            "Cost" >= 0 AND "Safety" >= 0 AND "Maximum" >= 0 AND "LeadDays" >= 0 AND "MinimumOrder" >= 0
            """));
        b.HasKey(x => new { x.OwnerId, x.ProductId });
        b.HasIndex(x => new { x.OwnerId, x.Sku }).IsUnique();
        b.HasIndex(x => new { x.OwnerId, x.Barcode }).IsUnique();
        b.Property(x => x.Version).IsConcurrencyToken();
        b.HasOne<CatalogEntry>().WithMany().HasForeignKey(x => new { x.OwnerId, x.ProductId })
            .HasPrincipalKey(x => new { x.OwnerId, x.Id }).OnDelete(DeleteBehavior.Restrict);
    }

    public void Configure(EntityTypeBuilder<Purchase> b)
    {
        b.ToTable("purchase_lines", t => t.HasCheckConstraint("ck_purchase_quantity", """
            "Requested" > 0 AND "Received" BETWEEN 0 AND "Requested" AND "Price" >= 0
            """));
        b.HasKey(x => new { x.OwnerId, x.Id });
        b.Property(x => x.Version).IsConcurrencyToken();
        b.HasIndex(x => new { x.OwnerId, x.GroupId });
        b.HasOne<CatalogEntry>().WithMany().HasForeignKey(x => new { x.OwnerId, x.ProductId })
            .HasPrincipalKey(x => new { x.OwnerId, x.Id }).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<CatalogEntry>().WithMany().HasForeignKey(x => new { x.OwnerId, x.SupplierId })
            .HasPrincipalKey(x => new { x.OwnerId, x.Id }).OnDelete(DeleteBehavior.Restrict);
    }

    public void Configure(EntityTypeBuilder<InventoryEvent> b)
    {
        b.ToTable("inventory_events");
        b.HasKey(x => new { x.OwnerId, x.Id });
        b.HasIndex(x => new { x.OwnerId, x.Recorded });
    }

    public void Configure(EntityTypeBuilder<SupplierProfile> b)
    {
        b.ToTable("supplier_profiles");
        b.HasKey(x => new { x.OwnerId, x.SupplierId });
        b.Property(x => x.Version).IsConcurrencyToken();
        b.HasOne<CatalogEntry>().WithMany().HasForeignKey(x => new { x.OwnerId, x.SupplierId })
            .HasPrincipalKey(x => new { x.OwnerId, x.Id }).OnDelete(DeleteBehavior.Restrict);
    }

    public void Configure(EntityTypeBuilder<Membership> b)
    {
        b.ToTable("memberships");
        b.HasKey(x => new { x.OwnerId, x.UserId });
        b.HasIndex(x => x.UserId);
        b.Property(x => x.Version).IsConcurrencyToken();
        b.HasOne<InventoryUser>().WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<InventoryUser>().WithMany().HasForeignKey(x => x.OwnerId).OnDelete(DeleteBehavior.Restrict);
    }

    public void Configure(EntityTypeBuilder<StockPosition> b)
    {
        b.ToTable("stock_positions", t => t.HasCheckConstraint("ck_stock_position", """
            "Quantity" >= 0 AND "Reserved" BETWEEN 0 AND "Quantity"
            """));
        b.HasKey(x => new { x.OwnerId, x.Id });
        b.Property(x => x.Version).IsConcurrencyToken();
        b.HasIndex(x => new { x.OwnerId, x.ProductId, x.Warehouse, x.Bin, x.Lot }).IsUnique();
        b.HasOne<CatalogEntry>().WithMany().HasForeignKey(x => new { x.OwnerId, x.ProductId })
            .HasPrincipalKey(x => new { x.OwnerId, x.Id }).OnDelete(DeleteBehavior.Restrict);
    }
}
