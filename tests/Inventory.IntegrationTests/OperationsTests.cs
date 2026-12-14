using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using NUnit.Framework;

namespace Inventory.IntegrationTests;

[TestFixture, Category("PostgreSQL")]
public sealed class OperationsTests
{
    [Test]
    public async Task ReceivingTwiceWithSameKeyCreditsOnceAndRemainsPrivate()
    {
        using var factory = new InventoryApiFactory();
        using var app = PostgresIntegrationTests.WithRuntimeConnection(factory,
            PostgresIntegrationTests.GetTestConnection("InventoryTest", "inventory_test_app"));
        using var client = await StockFlowTests.CreateOwnerAsync(app);
        using var other = await StockFlowTests.CreateOwnerAsync(app);
        async Task<Guid> Create(string path,string name = "Paper")
        {
            using var result = await client.PostAsJsonAsync("/api/" + path, new { name });
            return (await result.EnsureSuccessStatusCode().Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        }
        var productId = await Create("products");
        var supplierId = await Create("suppliers");
        var policy = new { version = Guid.Empty, sku = "sup1", supply = true, unit = "roll", maximum = 30, currency = "BRL", cost = 3 };
        var path = $"/api/operations/items/{productId}";
        (await client.PutAsJsonAsync(path, policy)).EnsureSuccessStatusCode();
        Assert.That((await other.PutAsJsonAsync(path, policy)).StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
        Assert.That((await client.PutAsJsonAsync(path, policy)).StatusCode, Is.EqualTo(HttpStatusCode.PreconditionFailed));
        const string purchases = "/api/operations/purchases";
        (await client.PostAsJsonAsync(purchases, new { operationId = Guid.NewGuid(), supplierId,
            lines = new[] { new { productId, quantity = 30, price = 4 } } })).EnsureSuccessStatusCode();
        foreach (var state in new[] { "PendingApproval", "Approved", "Ordered", "Receive" })
        {
            var order = (await client.GetFromJsonAsync<JsonElement>(purchases))[0].GetProperty("order");
            var url = purchases + "/" + order.GetProperty("id").GetGuid();
            var change = new { version = order.GetProperty("version").GetGuid(), operationId = Guid.NewGuid(), state, quantity = 10 };
            (await client.PostAsJsonAsync(url, change)).EnsureSuccessStatusCode();
            (await client.PostAsJsonAsync(url, change)).EnsureSuccessStatusCode();
        }
        var item = (await client.GetFromJsonAsync<JsonElement>("/api/operations/items?supply=true&search=sup1"))[0];
        Assert.That(item.GetProperty("quantity").GetInt32(), Is.EqualTo(10));
        Assert.That(item.GetProperty("pending").GetInt32(), Is.EqualTo(20));
        Assert.That(item.GetProperty("cost").GetDecimal(), Is.EqualTo(4m));
        Assert.That((await other.GetFromJsonAsync<JsonElement>(purchases)).GetArrayLength(), Is.Zero);
        var hits = await client.GetFromJsonAsync<JsonElement>("/api/operations/search?term=Paper");
        Assert.That(hits.GetArrayLength(),Is.EqualTo(2));
        Assert.That((await other.GetFromJsonAsync<JsonElement>("/api/operations/search?term=Paper")).GetArrayLength(),Is.Zero);
        var totals = await client.GetFromJsonAsync<JsonElement>("/api/operations/summary");
        Assert.That(totals.GetProperty("money")[0].GetProperty("value").GetDecimal(),Is.EqualTo(40m));
        Assert.That(totals.GetProperty("money")[0].GetProperty("purchases").GetDecimal(),Is.EqualTo(40m));
        var finished = await Create("products","Bundle");
        (await client.PutAsJsonAsync($"/api/operations/items/{finished}",policy with { sku="bundle",supply=false })).EnsureSuccessStatusCode();
        var product = await client.GetFromJsonAsync<JsonElement>($"/api/products/{finished}");
        var kit = new { operationId = Guid.NewGuid(),version = product.GetProperty("version").GetGuid(),
            quantity = 2, parts = new[] { new { productId,units = 3 } } };
        var kits = $"/api/operations/kits/{finished}";
        Assert.That((await client.PostAsJsonAsync(kits,kit with { quantity=4 })).StatusCode,Is.EqualTo(HttpStatusCode.Conflict));
        (await client.PostAsJsonAsync(kits,kit)).EnsureSuccessStatusCode();
        (await client.PostAsJsonAsync(kits,kit)).EnsureSuccessStatusCode();
        Assert.That((await client.GetFromJsonAsync<JsonElement>($"/api/products/{finished}")).GetProperty("quantity").GetInt32(),Is.EqualTo(2));
        Assert.That((await client.GetFromJsonAsync<JsonElement>($"/api/products/{productId}")).GetProperty("quantity").GetInt32(),Is.EqualTo(4));
        var offers = $"/api/operations/offers/{productId}";
        (await client.PostAsJsonAsync(offers,new { supplierId, price=3.5m,currency="BRL" })).EnsureSuccessStatusCode();
        Assert.That((await client.GetFromJsonAsync<JsonElement>(offers))[0].GetProperty("offer").GetProperty("price").GetDecimal(),Is.EqualTo(3.5m));
        var owner = (await client.GetFromJsonAsync<JsonElement>("/api/users/me")).GetProperty("userId").GetGuid();
        other.DefaultRequestHeaders.Add("X-Workspace", owner.ToString());
        Assert.That((await other.GetAsync("/api/products")).StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
    }
}
