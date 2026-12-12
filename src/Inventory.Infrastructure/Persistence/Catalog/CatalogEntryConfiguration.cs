using Inventory.Domain.Catalog;
using Inventory.Domain.Categories;
using Inventory.Domain.Users;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Inventory.Infrastructure.Persistence.Catalog;

internal sealed class CatalogEntryConfiguration : IEntityTypeConfiguration<CatalogEntry>
{
    internal const string UniqueName = "ux_catalog_owner_kind_name";

    public void Configure(EntityTypeBuilder<CatalogEntry> builder)
    {
        builder.ToTable("catalog_entries", table =>
        {
            table.HasCheckConstraint("ck_catalog_entries_kind",
                "kind = 1 OR (kind = 2 AND category_id IS NULL AND presentation IS NULL AND quantity = 0)");
            table.HasCheckConstraint("ck_catalog_entries_quantity", "quantity >= 0");
            table.HasCheckConstraint("ck_catalog_entries_product_details",
                "(minimum_quantity IS NULL OR minimum_quantity >= 0) AND (kind = 1 OR (minimum_quantity IS NULL AND supplier_id IS NULL))");
        });
        builder.HasKey(entry => entry.Id);
        builder.Property(entry => entry.Id).HasColumnName("id").ValueGeneratedNever();
        builder.Property(entry => entry.OwnerId).HasColumnName("owner_id");
        builder.Property(entry => entry.Kind).HasColumnName("kind");
        builder.Property(entry => entry.Name).HasColumnName("name").HasMaxLength(CatalogEntry.MaxTextLength);
        builder.Property(entry => entry.NormalizedName).HasColumnName("normalized_name")
            .UseCollation("C").HasMaxLength(CatalogEntry.MaxTextLength);
        builder.Property(entry => entry.Presentation).HasColumnName("presentation").HasMaxLength(CatalogEntry.MaxTextLength);
        builder.Property(entry => entry.CategoryId).HasColumnName("category_id");
        builder.Property(entry => entry.Quantity).HasColumnName("quantity");
        builder.Property(entry => entry.MinimumQuantity).HasColumnName("minimum_quantity");
        builder.Property(entry => entry.SupplierId).HasColumnName("supplier_id");
        builder.Property(entry => entry.IsActive).HasColumnName("is_active");
        builder.Property(entry => entry.Version).HasColumnName("version").IsConcurrencyToken();
        builder.HasIndex(entry => new { entry.OwnerId, entry.Kind, entry.NormalizedName })
            .IsUnique().HasDatabaseName(UniqueName);
        builder.HasOne<Category>().WithMany().HasForeignKey(entry => entry.CategoryId).OnDelete(DeleteBehavior.Restrict);
        builder.HasAlternateKey(entry => new { entry.OwnerId, entry.Id });
        builder.HasOne<CatalogEntry>().WithMany()
            .HasForeignKey(nameof(CatalogEntry.OwnerId), nameof(CatalogEntry.SupplierId))
            .HasPrincipalKey(nameof(CatalogEntry.OwnerId), nameof(CatalogEntry.Id))
            .OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<InventoryUser>().WithMany().HasForeignKey(entry => entry.OwnerId).OnDelete(DeleteBehavior.Restrict);
    }
}
