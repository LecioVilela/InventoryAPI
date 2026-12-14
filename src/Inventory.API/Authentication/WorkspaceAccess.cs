using System.Security.Claims;
using Inventory.Domain.Catalog;
using Inventory.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Inventory.API.Authentication;

public sealed class WorkspaceAccess(RequestDelegate next)
{
    public async Task InvokeAsync(HttpContext context)
    {
        var request = context.Request;
        if (!Guid.TryParse(context.User.FindFirstValue(InventoryJwt.SubjectClaim), out var actor))
        {
            await next(context);
            return;
        }
        var database = context.RequestServices.GetRequiredService<InventoryDbContext>();
        database.ActorId = actor;
        if (!request.Headers.TryGetValue("X-Workspace", out var value))
        {
            await next(context);
            return;
        }
        if (!Guid.TryParse(value.ToString(), out var owner))
        {
            context.Response.StatusCode = 400;
            return;
        }
        if (owner != actor)
        {
            var role = await database.Set<Membership>().Where(x => x.OwnerId == owner && x.UserId == actor && x.Accepted)
                .Select(x => x.Role).SingleOrDefaultAsync(context.RequestAborted);
            var controller = context.GetRouteValue("controller")?.ToString();
            var action = context.GetRouteValue("action")?.ToString();
            var write = !HttpMethods.IsGet(request.Method);
            var allowed = role switch
            {
                "Manager" => true,
                "Viewer" => !write,
                "Operator" => !write || controller == "Stock" && action == "Move" ||
                    controller is "Products" or "Suppliers" or "Categories" && action == "Create",
                _ => false
            };
            if (!allowed)
            {
                context.Response.StatusCode = 403;
                return;
            }
            context.Items["WorkspaceOwner"] = owner;
            context.Items["WorkspaceRole"] = role;
        }
        await next(context);
    }
}
