using Inventory.Domain.Categories;
using Inventory.Domain.Users;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Inventory.Infrastructure.Persistence.Categories;

internal sealed class CategoryConfiguration : IEntityTypeConfiguration<Category>
{
    internal const string UniqueOwnerNameIndex = "ux_categories_owner_normalized_name";

    public void Configure(EntityTypeBuilder<Category> builder)
    {
        builder.ToTable("categories", "inventory");
        builder.HasKey(category => category.Id).HasName("pk_categories");
        builder.Property(category => category.Id).HasColumnName("id").ValueGeneratedNever();
        builder.Property(category => category.OwnerId).HasColumnName("owner_id");
        builder.Property(category => category.Name).HasColumnName("name").HasMaxLength(Category.MaxNameLength).IsRequired();
        builder.Property(category => category.NormalizedName).HasColumnName("normalized_name")
            .HasMaxLength(Category.MaxNameLength).UseCollation("C").IsRequired();
        builder.Property(category => category.IsActive).HasColumnName("is_active");
        builder.Property(category => category.Version).HasColumnName("version").IsConcurrencyToken();
        builder.HasIndex(category => new { category.OwnerId, category.NormalizedName })
            .IsUnique().HasDatabaseName(UniqueOwnerNameIndex);
        builder.HasOne<InventoryUser>().WithMany().HasForeignKey(category => category.OwnerId)
            .OnDelete(DeleteBehavior.Restrict).HasConstraintName("fk_categories_users_owner_id");
    }
}
