using Inventory.Application.Users;
using Inventory.Domain.Users;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Inventory.Infrastructure.Persistence.Users;

internal sealed class PostgresUserStore(InventoryDbContext database) : IUserStore
{
    public async Task InsertIfNewAsync(InventoryUser user, CancellationToken cancellationToken)
    {
        database.Set<InventoryUser>().Add(user);
        try
        {
            await database.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException exception) when (exception.InnerException is PostgresException
            { SqlState: PostgresErrorCodes.UniqueViolation, ConstraintName: InventoryUserConfiguration.UniqueEmailIndex })
        {
            database.Entry(user).State = EntityState.Detached;
        }
    }

    public Task<InventoryUser?> FindByIdAsync(Guid id, CancellationToken cancellationToken) =>
        database.Set<InventoryUser>().AsNoTracking()
            .SingleOrDefaultAsync(user => user.Id == id, cancellationToken);

    public Task<InventoryUser?> FindByEmailAsync(string normalizedEmail, CancellationToken cancellationToken) =>
        database.Set<InventoryUser>().AsNoTracking()
            .SingleOrDefaultAsync(user => user.NormalizedEmail == normalizedEmail, cancellationToken);

    public async Task TryReplaceHashAsync(Guid id, string currentHash, string replacementHash,
        CancellationToken cancellationToken)
    {
        await database.Set<InventoryUser>().Where(user => user.Id == id && user.PasswordHash == currentHash)
            .ExecuteUpdateAsync(update => update.SetProperty(user => user.PasswordHash, replacementHash), cancellationToken);
    }
}
