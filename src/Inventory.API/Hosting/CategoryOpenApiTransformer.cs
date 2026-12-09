using Inventory.API.Controllers;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.OpenApi;
using Microsoft.OpenApi;

namespace Inventory.API.Hosting;

internal sealed class CategoryOpenApiTransformer : IOpenApiOperationTransformer
{
    public Task TransformAsync(OpenApiOperation operation, OpenApiOperationTransformerContext context,
        CancellationToken cancellationToken)
    {
        if (context.Description.ActionDescriptor is not ControllerActionDescriptor { ControllerName: "Categories" } action)
        {
            return Task.CompletedTask;
        }

        if (operation.Parameters?.FirstOrDefault(parameter => parameter.Name == "If-Match") is OpenApiParameter ifMatch)
        {
            ifMatch.Required = true;
            ifMatch.Description = "The exact strong ETag from the current category response.";
        }

        var isCreation = action.ActionName == nameof(CategoriesController.Create);
        if (action.ActionName != nameof(CategoriesController.List)
            && operation.Responses?.TryGetValue(isCreation ? "201" : "200", out var response) == true
            && response is OpenApiResponse success)
        {
            success.Headers ??= new Dictionary<string, IOpenApiHeader>();
            success.Headers["ETag"] = new OpenApiHeader
            {
                Description = "Current strong ETag to use on the next write.",
                Schema = new OpenApiSchema { Type = JsonSchemaType.String }
            };
            if (isCreation)
            {
                success.Headers["Location"] = new OpenApiHeader
                {
                    Description = "URL of the created category.",
                    Schema = new OpenApiSchema { Type = JsonSchemaType.String, Format = "uri" }
                };
            }
        }
        return Task.CompletedTask;
    }
}
