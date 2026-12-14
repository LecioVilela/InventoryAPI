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
    [TestCase("products")]
    [TestCase("suppliers")]
    public async Task SearchRestrictsBothListAndSummary(string module)
    {
        using var factory = new InventoryApiFactory();
        using var app = PostgresIntegrationTests.WithRuntimeConnection(factory,
            PostgresIntegrationTests.GetTestConnection("InventoryTest", "inventory_test_app"));
        using var owner = await CreateOwnerAsync(app);
        foreach (var name in new[] { "First 50% Tape", "Second 50x Tape" })
        {
            using var response = await owner.PostAsJsonAsync($"/api/{module}", new { name });
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Created));
        }
        var list = await owner.GetFromJsonAsync<JsonElement>($"/api/{module}?search=50%25%20tA");
        var summary = await owner.GetFromJsonAsync<JsonElement>($"/api/{module}/summary?search=50%25%20tA");
        Assert.That(list.GetProperty("items").GetArrayLength(), Is.EqualTo(1));
        Assert.That(list.GetProperty("items")[0].GetProperty("name").GetString(), Is.EqualTo("First 50% Tape"));
        Assert.That(summary.GetProperty("activeCount").GetInt32() + summary.GetProperty("inactiveCount").GetInt32(), Is.EqualTo(1));
    }

    [Test]
    public async Task LowStockIncludesAvailablePositiveBalancesAtOrBelowMinimum()
    {
        using var factory = new InventoryApiFactory();
        using var app = PostgresIntegrationTests.WithRuntimeConnection(factory,
            PostgresIntegrationTests.GetTestConnection("InventoryTest", "inventory_test_app"));
        using var owner = await CreateOwnerAsync(app);
        foreach (var (name, quantity, minimum) in new[]
                 { ("Below", 3, 5), ("At", 5, 5), ("Above", 6, 5), ("Zero", 0, 5) })
        {
            using var created = await owner.PostAsJsonAsync("/api/products", new { name, minimumQuantity = minimum });
            Assert.That(created.StatusCode, Is.EqualTo(HttpStatusCode.Created));
            var item = await created.Content.ReadFromJsonAsync<JsonElement>();
            if (quantity > 0)
            {
                using var add = await MoveAsync(owner, item.GetProperty("id").GetGuid(), item, "Add", quantity);
                Assert.That(add.StatusCode, Is.EqualTo(HttpStatusCode.NoContent));
            }
        }
        using var blockedResponse = await owner.PostAsJsonAsync("/api/products", new { name = "Blocked", minimumQuantity = 5 });
        var blockedProduct = await blockedResponse.Content.ReadFromJsonAsync<JsonElement>();
        var blockedId = blockedProduct.GetProperty("id").GetGuid();
        using var addBlocked = await MoveAsync(owner, blockedId, blockedProduct, "Add", 1);
        Assert.That(addBlocked.StatusCode, Is.EqualTo(HttpStatusCode.NoContent));
        using var currentBlocked = await owner.GetAsync($"/api/products/{blockedId}");
        using var block = new HttpRequestMessage(HttpMethod.Patch, $"/api/products/{blockedId}/status")
        {
            Content = JsonContent.Create(new { isActive = false })
        };
        block.Headers.IfMatch.Add(currentBlocked.Headers.ETag!);
        using var blocked = await owner.SendAsync(block);
        Assert.That(blocked.StatusCode, Is.EqualTo(HttpStatusCode.OK));

        using var categoryResponse = await owner.PostAsJsonAsync("/api/categories", new { name = "Inactive category" });
        var category = await categoryResponse.Content.ReadFromJsonAsync<JsonElement>();
        var categoryId = category.GetProperty("id").GetGuid();
        using var categoryProduct = await owner.PostAsJsonAsync("/api/products",
            new { name = "Category blocked", categoryId, minimumQuantity = 5 });
        var categoryItem = await categoryProduct.Content.ReadFromJsonAsync<JsonElement>();
        using var addCategory = await MoveAsync(owner, categoryItem.GetProperty("id").GetGuid(), categoryItem, "Add", 1);
        Assert.That(addCategory.StatusCode, Is.EqualTo(HttpStatusCode.NoContent));
        using var deactivate = new HttpRequestMessage(HttpMethod.Patch, $"/api/categories/{categoryId}/status")
        {
            Content = JsonContent.Create(new { isActive = false })
        };
        deactivate.Headers.IfMatch.Add(categoryResponse.Headers.ETag!);
        using var categoryBlocked = await owner.SendAsync(deactivate);
        Assert.That(categoryBlocked.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        using var unconfiguredResponse = await owner.PostAsJsonAsync("/api/products", new { name = "Unconfigured" });
        var unconfigured = await unconfiguredResponse.Content.ReadFromJsonAsync<JsonElement>();
        using var addUnconfigured = await MoveAsync(owner, unconfigured.GetProperty("id").GetGuid(), unconfigured, "Add", 1);
        Assert.That(addUnconfigured.StatusCode, Is.EqualTo(HttpStatusCode.NoContent));

        var low = await owner.GetFromJsonAsync<JsonElement>("/api/stock?lowStock=true");
        Assert.That(low.GetProperty("items").EnumerateArray().Select(item => item.GetProperty("name").GetString()),
            Is.EqualTo(new[] { "At", "Below" }));
        var summary = await owner.GetFromJsonAsync<JsonElement>("/api/stock/summary");
        Assert.That(summary.GetProperty("lowStockCount").GetInt32(), Is.EqualTo(2));
        Assert.That(summary.GetProperty("outOfStockCount").GetInt32(), Is.EqualTo(1));

        var physical = await owner.GetFromJsonAsync<JsonElement>(
            "/api/stock?lowStock=true&includeUnavailableInLowStock=true");
        Assert.That(physical.GetProperty("items").EnumerateArray().Select(item => item.GetProperty("name").GetString()),
            Is.EqualTo(new[] { "At", "Below", "Blocked", "Category blocked" }));
        var counts = await owner.GetFromJsonAsync<JsonElement>("/api/stock/summary?includeUnavailableInLowStock=true");
        Assert.That(counts.GetProperty("lowStockCount").GetInt32(), Is.EqualTo(4));
        Assert.That(counts.GetProperty("outOfStockCount").GetInt32(), Is.EqualTo(1));
        Assert.That(counts.GetProperty("activeCount").GetInt32(), Is.EqualTo(summary.GetProperty("activeCount").GetInt32()));
    }

    [Test]
    public async Task SupplierMustBeActiveAndOwnedUnlessAlreadyAssigned()
    {
        using var factory = new InventoryApiFactory();
        using var app = PostgresIntegrationTests.WithRuntimeConnection(factory,
            PostgresIntegrationTests.GetTestConnection("InventoryTest", "inventory_test_app"));
        using var owner = await CreateOwnerAsync(app);
        using var other = await CreateOwnerAsync(app);
        using var supplierResponse = await owner.PostAsJsonAsync("/api/suppliers", new { name = "Supplier" });
        var supplier = await supplierResponse.Content.ReadFromJsonAsync<JsonElement>();
        var supplierId = supplier.GetProperty("id").GetGuid();
        using var foreign = await other.PostAsJsonAsync("/api/products", new { name = "Foreign", supplierId });
        Assert.That(foreign.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
        using var negative = await owner.PostAsJsonAsync("/api/products", new { name = "Invalid", minimumQuantity = -1 });
        Assert.That(negative.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
        using var created = await owner.PostAsJsonAsync("/api/products", new { name = "Product", supplierId });
        Assert.That(created.StatusCode, Is.EqualTo(HttpStatusCode.Created));
        var product = await created.Content.ReadFromJsonAsync<JsonElement>();
        var id = product.GetProperty("id").GetGuid();
        using var deactivate = new HttpRequestMessage(HttpMethod.Patch, $"/api/suppliers/{supplierId}/status")
        {
            Content = JsonContent.Create(new { isActive = false })
        };
        deactivate.Headers.IfMatch.Add(supplierResponse.Headers.ETag!);
        using var disabled = await owner.SendAsync(deactivate);
        Assert.That(disabled.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        using var newLink = await owner.PostAsJsonAsync("/api/products", new { name = "New", supplierId });
        Assert.That(newLink.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
        using var edit = new HttpRequestMessage(HttpMethod.Put, $"/api/products/{id}")
        {
            Content = JsonContent.Create(new { name = "Renamed", supplierId })
        };
        edit.Headers.IfMatch.Add(created.Headers.ETag!);
        using var saved = await owner.SendAsync(edit);
        Assert.That(saved.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        product = await saved.Content.ReadFromJsonAsync<JsonElement>();
        Assert.That(product.GetProperty("supplierId").GetGuid(), Is.EqualTo(supplierId));
    }

    [Test]
    public async Task ProductMinimumAndSupplierSurviveOldClientUpdatesAndCanBeCleared()
    {
        using var factory = new InventoryApiFactory();
        using var app = PostgresIntegrationTests.WithRuntimeConnection(factory,
            PostgresIntegrationTests.GetTestConnection("InventoryTest", "inventory_test_app"));
        using var owner = await CreateOwnerAsync(app);
        using var supplierResponse = await owner.PostAsJsonAsync("/api/suppliers", new { name = "Supplier" });
        var supplier = await supplierResponse.Content.ReadFromJsonAsync<JsonElement>();
        var supplierId = supplier.GetProperty("id").GetGuid();
        using var created = await owner.PostAsJsonAsync("/api/products",
            new { name = "Product", minimumQuantity = 4, supplierId });
        Assert.That(created.StatusCode, Is.EqualTo(HttpStatusCode.Created));
        var product = await created.Content.ReadFromJsonAsync<JsonElement>();
        Assert.That(product.TryGetProperty("minimumQuantity", out var minimum), Is.True);
        Assert.That(minimum.GetInt32(), Is.EqualTo(4));
        Assert.That(product.GetProperty("supplierId").GetGuid(), Is.EqualTo(supplierId));
        var id = product.GetProperty("id").GetGuid();

        using var oldClientUpdate = new HttpRequestMessage(HttpMethod.Put, $"/api/products/{id}")
        {
            Content = JsonContent.Create(new { name = "Renamed", presentation = (string?)null, categoryId = (Guid?)null })
        };
        oldClientUpdate.Headers.IfMatch.Add(created.Headers.ETag!);
        using var updated = await owner.SendAsync(oldClientUpdate);
        Assert.That(updated.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        product = await updated.Content.ReadFromJsonAsync<JsonElement>();
        Assert.That(product.GetProperty("minimumQuantity").GetInt32(), Is.EqualTo(4));
        Assert.That(product.GetProperty("supplierId").GetGuid(), Is.EqualTo(supplierId));

        using var clear = new HttpRequestMessage(HttpMethod.Put, $"/api/products/{id}")
        {
            Content = JsonContent.Create(new { name = "Renamed", minimumQuantity = (int?)null, supplierId = (Guid?)null })
        };
        clear.Headers.IfMatch.Add(updated.Headers.ETag!);
        using var cleared = await owner.SendAsync(clear);
        Assert.That(cleared.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        product = await cleared.Content.ReadFromJsonAsync<JsonElement>();
        Assert.That(product.GetProperty("minimumQuantity").ValueKind, Is.EqualTo(JsonValueKind.Null));
        Assert.That(product.GetProperty("supplierId").ValueKind, Is.EqualTo(JsonValueKind.Null));
    }

    [Test]
    public async Task MovementHistoryIncludesAdjustmentsAndIsPrivate()
    {
        using var factory = new InventoryApiFactory();
        using var app = PostgresIntegrationTests.WithRuntimeConnection(factory,
            PostgresIntegrationTests.GetTestConnection("InventoryTest", "inventory_test_app"));
        using var owner = await CreateOwnerAsync(app);
        using var otherOwner = await CreateOwnerAsync(app);
        using var created = await owner.PostAsJsonAsync("/api/products", new { name = "History product" });
        var product = await created.Content.ReadFromJsonAsync<JsonElement>();
        var id = product.GetProperty("id").GetGuid();
        using var add = await MoveAsync(owner, id, product, "Add", 5);
        Assert.That(add.StatusCode, Is.EqualTo(HttpStatusCode.NoContent));
        product = await owner.GetFromJsonAsync<JsonElement>($"/api/products/{id}");
        using var adjust = await MoveAsync(owner, id, product, "Adjust", 2);
        Assert.That(adjust.StatusCode, Is.EqualTo(HttpStatusCode.NoContent));

        using var response = await owner.GetAsync("/api/stock/movements");
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        var history = await response.Content.ReadFromJsonAsync<JsonElement>();
        var rows = history.GetProperty("items").EnumerateArray().ToArray();
        Assert.That(rows, Has.Length.EqualTo(2));
        Assert.Multiple(() =>
        {
            Assert.That(rows[0].GetProperty("operation").GetString(), Is.EqualTo("Adjust"));
            Assert.That(rows[0].GetProperty("previousQuantity").GetInt32(), Is.EqualTo(5));
            Assert.That(rows[0].GetProperty("quantity").GetInt32(), Is.EqualTo(2));
            Assert.That(rows[0].GetProperty("productName").GetString(), Is.EqualTo("History product"));
            Assert.That(rows[1].GetProperty("operation").GetString(), Is.EqualTo("Add"));
        });
        var foreign = await otherOwner.GetFromJsonAsync<JsonElement>("/api/stock/movements");
        Assert.That(foreign.GetProperty("items").GetArrayLength(), Is.Zero);
        using var invalidCursor = await owner.GetAsync($"/api/stock/movements?beforeId={Guid.NewGuid():D}");
        Assert.That(invalidCursor.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
    }

    [Test]
    public async Task MovementHistoryPagesWithoutDuplicates()
    {
        using var factory = new InventoryApiFactory();
        using var app = PostgresIntegrationTests.WithRuntimeConnection(factory,
            PostgresIntegrationTests.GetTestConnection("InventoryTest", "inventory_test_app"));
        using var owner = await CreateOwnerAsync(app);
        using var created = await owner.PostAsJsonAsync("/api/products", new { name = "History pagination" });
        var product = await created.Content.ReadFromJsonAsync<JsonElement>();
        var id = product.GetProperty("id").GetGuid();
        for (var index = 0; index < 21; index++)
        {
            using var move = await MoveAsync(owner, id, product, "Add", 1);
            Assert.That(move.StatusCode, Is.EqualTo(HttpStatusCode.NoContent));
            product = await owner.GetFromJsonAsync<JsonElement>($"/api/products/{id}");
        }

        using var other = await owner.PostAsJsonAsync("/api/products", new { name = "Other product" });
        var otherProduct = await other.Content.ReadFromJsonAsync<JsonElement>();
        using var added = await MoveAsync(owner, otherProduct.GetProperty("id").GetGuid(), otherProduct, "Add", 3);
        Assert.That(added.StatusCode, Is.EqualTo(HttpStatusCode.NoContent));

        var url = $"/api/stock/movements?productId={id:D}";
        using var otherOwner = await CreateOwnerAsync(app);
        var foreign = await otherOwner.GetFromJsonAsync<JsonElement>(url);
        Assert.That(foreign.GetProperty("items").GetArrayLength(), Is.Zero);
        var first = await owner.GetFromJsonAsync<JsonElement>(url);
        Assert.That(first.GetProperty("items").EnumerateArray().All(row => row.GetProperty("productId").GetGuid() == id), Is.True);
        Assert.That(first.GetProperty("items").GetArrayLength(), Is.EqualTo(20));
        Assert.That(first.TryGetProperty("nextRecordedAt", out var nextRecordedAt), Is.True);
        var before = Uri.EscapeDataString(nextRecordedAt.GetString()!);
        var beforeId = first.GetProperty("nextId").GetGuid();
        var second = await owner.GetFromJsonAsync<JsonElement>($"{url}&before={before}&beforeId={beforeId:D}");
        Assert.That(second.GetProperty("items").GetArrayLength(), Is.EqualTo(1));
        var firstIds = first.GetProperty("items").EnumerateArray().Select(row => row.GetProperty("id").GetGuid()).ToHashSet();
        Assert.That(firstIds, Does.Not.Contain(second.GetProperty("items")[0].GetProperty("id").GetGuid()));
        Assert.That(second.GetProperty("nextId").ValueKind, Is.EqualTo(JsonValueKind.Null));
    }

    [Test]
    public async Task ProductSearchMatchesLiteralSubstringWithinOwnersProducts()
    {
        using var factory = new InventoryApiFactory();
        using var app = PostgresIntegrationTests.WithRuntimeConnection(factory,
            PostgresIntegrationTests.GetTestConnection("InventoryTest", "inventory_test_app"));
        using var owner = await CreateOwnerAsync(app);
        using var otherOwner = await CreateOwnerAsync(app);
        foreach (var name in new[] { "Adhesive Tape", "Gauze", "Tape 100%" })
        {
            using var created = await owner.PostAsJsonAsync("/api/products", new { name });
            Assert.That(created.StatusCode, Is.EqualTo(HttpStatusCode.Created));
        }
        using var foreign = await otherOwner.PostAsJsonAsync("/api/products", new { name = "Adhesive foreign" });
        Assert.That(foreign.StatusCode, Is.EqualTo(HttpStatusCode.Created));

        var matches = await owner.GetFromJsonAsync<JsonElement>("/api/products?search=hes");
        Assert.That(matches.GetProperty("items").EnumerateArray().Select(item => item.GetProperty("name").GetString()),
            Is.EqualTo(new[] { "Adhesive Tape" }));
        var percent = await owner.GetFromJsonAsync<JsonElement>("/api/products?search=%25");
        Assert.That(percent.GetProperty("items").EnumerateArray().Select(item => item.GetProperty("name").GetString()),
            Is.EqualTo(new[] { "Tape 100%" }));
    }

    [Test]
    public async Task AdjustWithoutAmountDoesNotResetStock()
    {
        using var factory = new InventoryApiFactory();
        using var app = PostgresIntegrationTests.WithRuntimeConnection(factory,
            PostgresIntegrationTests.GetTestConnection("InventoryTest", "inventory_test_app"));
        using var owner = await CreateOwnerAsync(app);
        using var created = await owner.PostAsJsonAsync("/api/products", new { name = "Test product" });
        var product = await created.Content.ReadFromJsonAsync<JsonElement>();
        var id = product.GetProperty("id").GetGuid();
        using var add = await MoveAsync(owner, id, product, "Add", 5);
        Assert.That(add.StatusCode, Is.EqualTo(HttpStatusCode.NoContent));
        product = await owner.GetFromJsonAsync<JsonElement>($"/api/products/{id}");

        using var missing = await owner.PostAsJsonAsync($"/api/stock/{id}/movements",
            new { operationId = Guid.NewGuid(), version = product.GetProperty("version").GetGuid(), operation = "Adjust" });

        Assert.That(missing.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
        using var nullAmount = await owner.PostAsJsonAsync($"/api/stock/{id}/movements",
            new { operationId = Guid.NewGuid(), version = product.GetProperty("version").GetGuid(), operation = "Adjust", amount = (int?)null });
        Assert.That(nullAmount.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
        var unchanged = await owner.GetFromJsonAsync<JsonElement>($"/api/products/{id}");
        Assert.That(unchanged.GetProperty("quantity").GetInt32(), Is.EqualTo(5));

        using var explicitZero = await MoveAsync(owner, id, unchanged, "Adjust", 0);
        Assert.That(explicitZero.StatusCode, Is.EqualTo(HttpStatusCode.NoContent));
        var adjusted = await owner.GetFromJsonAsync<JsonElement>($"/api/products/{id}");
        Assert.That(adjusted.GetProperty("quantity").GetInt32(), Is.Zero);
    }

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

    internal static async Task<HttpClient> CreateOwnerAsync(WebApplicationFactory<Program> app, string? address = null)
    {
        var client = app.CreateClient(new() { BaseAddress = new Uri("https://localhost") });
        var email = address ?? $"stock-{Guid.NewGuid():N}@example.test";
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
