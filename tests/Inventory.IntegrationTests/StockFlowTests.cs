using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using NUnit.Framework;

namespace Inventory.IntegrationTests;

[TestFixture]
[Category("PostgreSQL")]
public sealed class StockFlowTests
{
    [Test]
    public async Task ProductAndSupplierArePrivateAndStockMovementCanBeRetriedWithoutAddingUnitsTwice()
    {
        using var factory = new InventoryApiFactory();
        using var app = PostgresIntegrationTests.WithRuntimeConnection(factory,
            PostgresIntegrationTests.GetTestConnection("InventoryTest", "inventory_test_app"));
        using var owner = await CreateOwnerAsync(app);
        using var otherOwner = await CreateOwnerAsync(app);

        using var categoryResponse = await owner.PostAsJsonAsync("/api/categories", new { name = "Supplies" });
        Assert.That(categoryResponse.StatusCode, Is.EqualTo(HttpStatusCode.Created));
        var category = await categoryResponse.Content.ReadFromJsonAsync<JsonElement>();
        var categoryId = category.GetProperty("id").GetGuid();
        var productInput = new { name = "Vial", presentation = "10 mL", categoryId };
        using var forbiddenCategory = await otherOwner.PostAsJsonAsync("/api/products", productInput);
        Assert.That(forbiddenCategory.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
        using var createdProduct = await owner.PostAsJsonAsync("/api/products", productInput);
        Assert.That(createdProduct.StatusCode, Is.EqualTo(HttpStatusCode.Created));
        var product = await createdProduct.Content.ReadFromJsonAsync<JsonElement>();
        Assert.That(product.GetProperty("isActive").GetBoolean(), Is.False);
        Assert.That(product.GetProperty("isManuallyBlocked").GetBoolean(), Is.False);
        var id = product.GetProperty("id").GetGuid();
        var firstVersion = product.GetProperty("version").GetGuid();
        using var supplier = await owner.PostAsJsonAsync("/api/suppliers", new { name = "Vial" });
        Assert.That(supplier.StatusCode, Is.EqualTo(HttpStatusCode.Created));
        using var foreignProduct = await otherOwner.GetAsync($"/api/products/{id}");
        Assert.That(foreignProduct.StatusCode, Is.EqualTo(HttpStatusCode.NotFound));

        var movement = new { operationId = Guid.NewGuid(), version = firstVersion, operation = "Add", amount = 10 };
        using var add = await owner.PostAsJsonAsync($"/api/stock/{id}/movements", movement);
        using var duplicate = await owner.PostAsJsonAsync($"/api/stock/{id}/movements", movement);
        Assert.That(add.StatusCode, Is.EqualTo(HttpStatusCode.NoContent));
        Assert.That(duplicate.StatusCode, Is.EqualTo(HttpStatusCode.NoContent));

        using var latest = await owner.GetAsync($"/api/products/{id}");
        var available = await latest.Content.ReadFromJsonAsync<JsonElement>();
        Assert.That(available.GetProperty("isActive").GetBoolean(), Is.True);
        using var status = new HttpRequestMessage(HttpMethod.Patch, $"/api/products/{id}/status")
        {
            Content = JsonContent.Create(new { isActive = false })
        };
        status.Headers.IfMatch.Add(latest.Headers.ETag!);
        using var deactivated = await owner.SendAsync(status);
        Assert.That(deactivated.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        var changed = await deactivated.Content.ReadFromJsonAsync<JsonElement>();
        using var blocked = await owner.PostAsJsonAsync($"/api/stock/{id}/movements",
            new { operationId = Guid.NewGuid(), version = changed.GetProperty("version").GetGuid(), operation = "Remove", amount = 1 });
        Assert.That(blocked.StatusCode, Is.EqualTo(HttpStatusCode.Conflict));

        Assert.That(changed.GetProperty("isManuallyBlocked").GetBoolean(), Is.True);
        using var restocked = await MoveAsync(owner, id, changed, "Add", 2);
        Assert.That(restocked.StatusCode, Is.EqualTo(HttpStatusCode.NoContent));

        var stock = await owner.GetFromJsonAsync<JsonElement>("/api/stock?isActive=false");
        var item = stock.GetProperty("items")[0];
        Assert.That(item.GetProperty("quantity").GetInt32(), Is.EqualTo(12));
        Assert.That(item.GetProperty("isActive").GetBoolean(), Is.False);
        Assert.That(item.GetProperty("isManuallyBlocked").GetBoolean(), Is.True);
        Assert.That(item.GetProperty("categoryName").GetString(), Is.EqualTo("Supplies"));
        var stockSummary = await owner.GetFromJsonAsync<JsonElement>("/api/stock/summary");
        var supplierSummary = await owner.GetFromJsonAsync<JsonElement>("/api/suppliers/summary");
        Assert.That(stockSummary.GetProperty("inactiveCount").GetInt32(), Is.EqualTo(1));
        Assert.That(supplierSummary.GetProperty("activeCount").GetInt32(), Is.EqualTo(1));
        Assert.That(stockSummary.GetProperty("outOfStockCount").GetInt32(), Is.Zero);
        var history = await owner.GetFromJsonAsync<JsonElement>("/api/stock/recent-movements");
        var otherHistory = await otherOwner.GetFromJsonAsync<JsonElement>("/api/stock/recent-movements");
        Assert.That(history.EnumerateArray().Select(row => row.GetProperty("quantityChange").GetInt32()),
            Is.EqualTo(new[] { 2, 10 }));
        Assert.That(otherHistory.GetArrayLength(), Is.Zero);
    }

    [Test]
    public async Task ZeroBalanceAcrossPagesReturnsToInactiveAndRecentHistoryIsLimited()
    {
        using var factory = new InventoryApiFactory();
        using var app = PostgresIntegrationTests.WithRuntimeConnection(factory,
            PostgresIntegrationTests.GetTestConnection("InventoryTest", "inventory_test_app"));
        using var owner = await CreateOwnerAsync(app);

        JsonElement product = default;
        for (var index = 0; index < 21; index++)
        {
            using var response = await owner.PostAsJsonAsync("/api/products", new { name = $"Vial {index:D2}" });
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Created));
            if (index == 0)
            {
                product = await response.Content.ReadFromJsonAsync<JsonElement>();
            }
        }

        var summary = await owner.GetFromJsonAsync<JsonElement>("/api/stock/summary");
        Assert.That(summary.GetProperty("outOfStockCount").GetInt32(), Is.EqualTo(21));
        var firstPage = await owner.GetFromJsonAsync<JsonElement>("/api/stock?outOfStock=true");
        var secondPage = await owner.GetFromJsonAsync<JsonElement>("/api/stock?page=2&outOfStock=true");
        Assert.That(firstPage.GetProperty("items").GetArrayLength(), Is.EqualTo(20));
        Assert.That(firstPage.GetProperty("hasNextPage").GetBoolean(), Is.True);
        Assert.That(secondPage.GetProperty("items").GetArrayLength(), Is.EqualTo(1));

        var id = product.GetProperty("id").GetGuid();
        foreach (var amount in new[] { 8, -3, 4, -9 })
        {
            using var response = await MoveAsync(owner, id, product, amount > 0 ? "Add" : "Remove", Math.Abs(amount));
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.NoContent));
            product = await owner.GetFromJsonAsync<JsonElement>($"/api/products/{id}");
            var quantity = product.GetProperty("quantity").GetInt32();
            Assert.That(product.GetProperty("isActive").GetBoolean(), Is.EqualTo(quantity > 0));
            Assert.That(product.GetProperty("isManuallyBlocked").GetBoolean(), Is.False);

            var stock = await owner.GetFromJsonAsync<JsonElement>("/api/stock?isActive=true");
            Assert.That(stock.GetProperty("items").GetArrayLength(), Is.EqualTo(quantity > 0 ? 1 : 0));
            var productsSummary = await owner.GetFromJsonAsync<JsonElement>("/api/products/summary");
            Assert.That(productsSummary.GetProperty("inactiveCount").GetInt32(), Is.EqualTo(quantity > 0 ? 20 : 21));
        }

        var recent = await owner.GetFromJsonAsync<JsonElement>("/api/stock/recent-movements");
        Assert.That(recent.EnumerateArray().Select(row => row.GetProperty("quantityChange").GetInt32()),
            Is.EqualTo(new[] { -9, 4, -3 }));
        Assert.That(recent[0].GetProperty("productName").GetString(), Is.EqualTo("Vial 00"));
        Assert.That(product.GetProperty("quantity").GetInt32(), Is.Zero);
    }

    [Test]
    public async Task InactiveCategoryBlocksOutgoingStockWithoutChangingBalanceOrManualStatus()
    {
        using var factory = new InventoryApiFactory();
        using var app = PostgresIntegrationTests.WithRuntimeConnection(factory,
            PostgresIntegrationTests.GetTestConnection("InventoryTest", "inventory_test_app"));
        using var owner = await CreateOwnerAsync(app);

        using var categoryResponse = await owner.PostAsJsonAsync("/api/categories", new { name = "Supplies" });
        Assert.That(categoryResponse.StatusCode, Is.EqualTo(HttpStatusCode.Created));
        var category = await categoryResponse.Content.ReadFromJsonAsync<JsonElement>();
        var categoryId = category.GetProperty("id").GetGuid();
        using var created = await owner.PostAsJsonAsync("/api/products", new { name = "Vial", categoryId });
        Assert.That(created.StatusCode, Is.EqualTo(HttpStatusCode.Created));
        var product = await created.Content.ReadFromJsonAsync<JsonElement>();
        var id = product.GetProperty("id").GetGuid();
        var productPath = $"/api/products/{id}";

        using var add = await MoveAsync(owner, id, product, "Add", 10);
        Assert.That(add.StatusCode, Is.EqualTo(HttpStatusCode.NoContent));
        await SetCategoryStatusAsync(false);

        product = await owner.GetFromJsonAsync<JsonElement>(productPath);
        Assert.That(product.GetProperty("quantity").GetInt32(), Is.EqualTo(10));
        Assert.That(product.GetProperty("isActive").GetBoolean(), Is.False);
        Assert.That(product.GetProperty("isManuallyBlocked").GetBoolean(), Is.False);
        Assert.That(product.GetProperty("isBlockedByCategory").GetBoolean(), Is.True);
        foreach (var module in new[] { "products", "stock" })
        {
            var active = await owner.GetFromJsonAsync<JsonElement>($"/api/{module}?isActive=true");
            var inactive = await owner.GetFromJsonAsync<JsonElement>($"/api/{module}?isActive=false");
            var summary = await owner.GetFromJsonAsync<JsonElement>($"/api/{module}/summary");
            Assert.That(active.GetProperty("items").GetArrayLength(), Is.Zero);
            Assert.That(inactive.GetProperty("items")[0].GetProperty("id").GetGuid(), Is.EqualTo(id));
            Assert.That(summary.GetProperty("inactiveCount").GetInt32(), Is.EqualTo(1));
            Assert.That(summary.GetProperty("outOfStockCount").GetInt32(), Is.Zero);
        }

        using var removal = await MoveAsync(owner, id, product, "Remove", 1);
        using var downwardAdjustment = await MoveAsync(owner, id, product, "Adjust", 9);
        Assert.That(removal.StatusCode, Is.EqualTo(HttpStatusCode.Conflict));
        Assert.That(downwardAdjustment.StatusCode, Is.EqualTo(HttpStatusCode.Conflict));
        using var restock = await MoveAsync(owner, id, product, "Add", 2);
        Assert.That(restock.StatusCode, Is.EqualTo(HttpStatusCode.NoContent));

        await SetCategoryStatusAsync(true);
        using var reactivated = await owner.GetAsync(productPath);
        product = await reactivated.Content.ReadFromJsonAsync<JsonElement>();
        Assert.That(product.GetProperty("quantity").GetInt32(), Is.EqualTo(12));
        Assert.That(product.GetProperty("isActive").GetBoolean(), Is.True);
        Assert.That(product.GetProperty("isBlockedByCategory").GetBoolean(), Is.False);
        using var allowedRemoval = await MoveAsync(owner, id, product, "Remove", 1);
        Assert.That(allowedRemoval.StatusCode, Is.EqualTo(HttpStatusCode.NoContent));

        using var latest = await owner.GetAsync(productPath);
        using var manualBlock = new HttpRequestMessage(HttpMethod.Patch, $"{productPath}/status")
        {
            Content = JsonContent.Create(new { isActive = false })
        };
        manualBlock.Headers.IfMatch.Add(latest.Headers.ETag!);
        using var blocked = await owner.SendAsync(manualBlock);
        Assert.That(blocked.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        await SetCategoryStatusAsync(false);
        await SetCategoryStatusAsync(true);
        product = await owner.GetFromJsonAsync<JsonElement>(productPath);
        Assert.That(product.GetProperty("isActive").GetBoolean(), Is.False);
        Assert.That(product.GetProperty("isManuallyBlocked").GetBoolean(), Is.True);
        Assert.That(product.GetProperty("isBlockedByCategory").GetBoolean(), Is.False);

        async Task SetCategoryStatusAsync(bool isActive)
        {
            using var current = await owner.GetAsync($"/api/categories/{categoryId}");
            using var request = new HttpRequestMessage(HttpMethod.Patch, $"/api/categories/{categoryId}/status")
            {
                Content = JsonContent.Create(new { isActive })
            };
            request.Headers.IfMatch.Add(current.Headers.ETag!);
            using var response = await owner.SendAsync(request);
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        }
    }

    private static Task<HttpResponseMessage> MoveAsync(HttpClient client, Guid id, JsonElement product, string operation, int amount) =>
        client.PostAsJsonAsync($"/api/stock/{id}/movements",
            new { operationId = Guid.NewGuid(), version = product.GetProperty("version").GetGuid(), operation, amount });

    private static async Task<HttpClient> CreateOwnerAsync(WebApplicationFactory<Program> app)
    {
        var client = app.CreateClient(new() { BaseAddress = new Uri("https://localhost") });
        var email = $"stock-{Guid.NewGuid():N}@example.test";
        const string password = "synthetic-stock-password";
        using var registration = await client.PostAsJsonAsync("/api/users", new { username = "Demo User", email, password });
        Assert.That(registration.StatusCode, Is.EqualTo(HttpStatusCode.NoContent));
        using var login = await client.PutAsJsonAsync("/api/users/login", new { email, password });
        Assert.That(login.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        var session = await login.Content.ReadFromJsonAsync<JsonElement>();
        client.DefaultRequestHeaders.Authorization = new("Bearer", session.GetProperty("AccessToken").GetString());
        return client;
    }
}
