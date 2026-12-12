using Inventory.Domain.Catalog;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Inventory.Infrastructure.Persistence.Catalog;

internal sealed class StockMovementConfiguration : IEntityTypeConfiguration<StockMovement>
{
    internal const string PrimaryKey = "pk_stock_movements";

    public void Configure(EntityTypeBuilder<StockMovement> builder)
    {
        builder.ToTable("stock_movements", table => table.HasCheckConstraint("ck_stock_movement_quantities",
            "amount >= 0 AND previous_quantity >= 0 AND quantity >= 0 AND operation BETWEEN 1 AND 3"));
        builder.HasKey(movement => new { movement.OwnerId, movement.Id }).HasName(PrimaryKey);
        builder.Property(movement => movement.Id).HasColumnName("id").ValueGeneratedNever();
        builder.Property(movement => movement.OwnerId).HasColumnName("owner_id");
        builder.Property(movement => movement.ProductId).HasColumnName("product_id");
        builder.Property(movement => movement.Operation).HasColumnName("operation");
        builder.Property(movement => movement.Amount).HasColumnName("amount");
        builder.Property(movement => movement.PreviousQuantity).HasColumnName("previous_quantity");
        builder.Property(movement => movement.Quantity).HasColumnName("quantity");
        builder.Property(movement => movement.RecordedAt).HasColumnName("recorded_at");
        builder.HasIndex(movement => new { movement.OwnerId, movement.RecordedAt, movement.Id });
        builder.HasOne<CatalogEntry>().WithMany().HasForeignKey(movement => movement.ProductId).OnDelete(DeleteBehavior.Restrict);
    }
}
