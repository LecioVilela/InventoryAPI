using Inventory.API.Controllers;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using NUnit.Framework;

namespace Inventory.IntegrationTests;

[TestFixture]
public sealed class ModuleRoutesTests
{
    [TestCase("api/products")]
    [TestCase("api/products/summary")]
    [TestCase("api/stock")]
    [TestCase("api/stock/summary")]
    [TestCase("api/stock/recent-movements")]
    [TestCase("api/stock/movements")]
    [TestCase("api/stock/{id:guid}/movements")]
    [TestCase("api/suppliers")]
    [TestCase("api/suppliers/summary")]
    public void ModuleRoutesDeclareAuthentication(string path)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddControllers().AddApplicationPart(typeof(ProductsController).Assembly);
        using var provider = services.BuildServiceProvider();
        var actions = provider.GetRequiredService<IActionDescriptorCollectionProvider>().ActionDescriptors.Items;
        var routes = actions.Where(action => action.AttributeRouteInfo?.Template == path).ToArray();

        Assert.That(routes, Is.Not.Empty);
        Assert.That(routes.All(action => action.EndpointMetadata.OfType<IAuthorizeData>().Any()), Is.True);
    }
}
