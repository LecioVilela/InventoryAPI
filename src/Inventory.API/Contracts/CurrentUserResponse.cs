namespace Inventory.API.Contracts;

public sealed record CurrentUserResponse(Guid UserId, string UserName);
