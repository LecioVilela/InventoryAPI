using System.Text.Json.Serialization;

namespace Inventory.API.Contracts;

public sealed record LoginResponse([property: JsonPropertyName("AccessToken")] string AccessToken);
