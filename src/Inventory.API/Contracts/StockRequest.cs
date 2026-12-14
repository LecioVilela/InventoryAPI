using System.ComponentModel.DataAnnotations;

namespace Inventory.API.Contracts;

public sealed record StockRequest(Guid OperationId, Guid Version, [Required] string Operation, [Required] int? Amount,
    [StringLength(160)] string? Reason = null, [StringLength(80)] string? Department = null, string? Purpose = null);
