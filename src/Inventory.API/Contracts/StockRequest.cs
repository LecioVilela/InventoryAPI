using System.ComponentModel.DataAnnotations;

namespace Inventory.API.Contracts;

public sealed record StockRequest(Guid OperationId, Guid Version, [Required] string Operation, [Required] int? Amount);
