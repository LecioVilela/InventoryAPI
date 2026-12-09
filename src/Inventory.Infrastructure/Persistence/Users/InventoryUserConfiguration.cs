using Inventory.Domain.Users;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Inventory.Infrastructure.Persistence.Users;

internal sealed class InventoryUserConfiguration : IEntityTypeConfiguration<InventoryUser>
{
    internal const string UniqueEmailIndex = "ux_users_normalized_email";

    public void Configure(EntityTypeBuilder<InventoryUser> builder)
    {
        builder.ToTable("users", "inventory");
        builder.HasKey(user => user.Id).HasName("pk_users");
        builder.Property(user => user.Id).HasColumnName("id").ValueGeneratedNever();
        builder.Property(user => user.Username).HasColumnName("username").HasMaxLength(80).IsRequired();
        builder.Property(user => user.NormalizedEmail).HasColumnName("normalized_email")
            .HasMaxLength(254).UseCollation("C").IsRequired();
        builder.Property(user => user.PasswordHash).HasColumnName("password_hash").IsRequired();
        builder.HasIndex(user => user.NormalizedEmail).IsUnique().HasDatabaseName(UniqueEmailIndex);
    }
}
