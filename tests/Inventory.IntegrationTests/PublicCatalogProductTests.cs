using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Inventory.API.Integrations;
using Microsoft.Extensions.DependencyInjection;
using NUnit.Framework;

namespace Inventory.IntegrationTests;

[TestFixture, Category("PostgreSQL")]
public sealed class PublicCatalogProductTests
{
    private const string Ssd = "740617344790";
    private const string Creatine = "7899941206465";
    private const string Glutamine = "7908793300945";

    [Test]
    public async Task Public_catalogs_support_typed_search_and_save_the_confirmed_product_once()
    {
        using var factory = new InventoryApiFactory();
        using var runtime = PostgresIntegrationTests.WithRuntimeConnection(factory,
            PostgresIntegrationTests.GetTestConnection("InventoryTest", "inventory_test_app"));
        var catalog = new CatalogHandler();
        using var app = runtime.WithWebHostBuilder(builder => builder.ConfigureServices(services =>
            services.AddHttpClient<PublicProductCatalog>().ConfigurePrimaryHttpMessageHandler(() => catalog)));
        using var client = await StockFlowTests.CreateOwnerAsync(app);
        using var other = await StockFlowTests.CreateOwnerAsync(app);
        var hardware = await CreateCategoryAsync(client, "Hardware");
        var supplements = await CreateCategoryAsync(client, "Supplements");

        var found = await client.GetFromJsonAsync<JsonElement>($"/api/products/lookup?query={Ssd}");
        Assert.That(found[0].GetProperty("categoryId").GetGuid(), Is.EqualTo(hardware));
        Assert.That(found[0].GetProperty("source").GetString(), Is.EqualTo("UPCitemdb"));
        Assert.That(catalog.Requests, Is.EqualTo(new[] { "api.upcitemdb.com" }));
        var fallback = await client.GetFromJsonAsync<JsonElement>($"/api/products/lookup?query={Creatine}");
        Assert.That(fallback[0].GetProperty("categoryId").GetGuid(), Is.EqualTo(supplements));
        Assert.That(fallback[0].GetProperty("source").GetString(), Is.EqualTo("Open Food Facts"));
        Assert.That(fallback[0].GetProperty("packageSize").GetString(), Is.EqualTo("250 g"));
        var glutamine = await client.GetFromJsonAsync<JsonElement>($"/api/products/lookup?query={Glutamine}");
        Assert.That(glutamine[0].GetProperty("categoryId").GetGuid(), Is.EqualTo(supplements));
        Assert.That(glutamine[0].GetProperty("packageSize").ValueKind, Is.EqualTo(JsonValueKind.Null));
        var byName = await client.GetFromJsonAsync<JsonElement>("/api/products/lookup?query=creatina");
        Assert.That(byName[0].GetProperty("categoryId").GetGuid(), Is.EqualTo(supplements));
        Assert.That(byName.EnumerateArray().Count(item => item.GetProperty("barcode").GetString() == Creatine), Is.EqualTo(1));
        Assert.That(catalog.Requests, Does.Contain("search.openfoodfacts.org"));
        var otherResult = await other.GetFromJsonAsync<JsonElement>($"/api/products/lookup?query={Ssd}");
        Assert.That(otherResult[0].GetProperty("categoryId").ValueKind, Is.EqualTo(JsonValueKind.Null));

        var draft = new { name = "Kingston NV3", categoryId = hardware, barcode = Ssd };
        using var rejected = await other.PostAsJsonAsync("/api/products", draft);
        Assert.That(rejected.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
        using var created = await client.PostAsJsonAsync("/api/products", draft);
        Assert.That(created.StatusCode, Is.EqualTo(HttpStatusCode.Created), await created.Content.ReadAsStringAsync());
        var product = await created.Content.ReadFromJsonAsync<JsonElement>();
        Assert.That(product.GetProperty("quantity").GetInt32(), Is.Zero);
        Assert.That(product.GetProperty("categoryId").GetGuid(), Is.EqualTo(hardware));

        var requests = catalog.Requests.Count;
        var existing = await client.GetFromJsonAsync<JsonElement>($"/api/products/lookup?query={Ssd}");
        Assert.That(existing[0].GetProperty("existingProductId").GetGuid(), Is.EqualTo(product.GetProperty("id").GetGuid()));
        Assert.That(catalog.Requests.Count, Is.EqualTo(requests));
        var operations = await client.GetFromJsonAsync<JsonElement>($"/api/operations/items?search={Ssd}");
        Assert.That(operations[0].GetProperty("barcode").GetString(), Is.EqualTo(Ssd.PadLeft(14, '0')));

        using var duplicate = await client.PostAsJsonAsync("/api/products", draft with { name = "Duplicate", barcode = Ssd.PadLeft(14, '0') });
        Assert.That(duplicate.StatusCode, Is.EqualTo(HttpStatusCode.Conflict));

        var partial = await client.GetFromJsonAsync<JsonElement>("/api/products/lookup?query=creatina+rate");
        Assert.That(partial[0].GetProperty("source").GetString(), Is.EqualTo("Open Food Facts"));
        using var quota = await client.GetAsync("/api/products/lookup?query=quota");
        Assert.That(quota.StatusCode, Is.EqualTo(HttpStatusCode.TooManyRequests));
        using var removed = await client.GetAsync("/api/products/cosmos?query=SSD");
        Assert.That(removed.StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
    }

    private static async Task<Guid> CreateCategoryAsync(HttpClient client, string name)
    {
        using var response = await client.PostAsJsonAsync("/api/categories", new { name });
        var category = await response.EnsureSuccessStatusCode().Content.ReadFromJsonAsync<JsonElement>();
        return category.GetProperty("id").GetGuid();
    }

    private sealed class CatalogHandler : HttpMessageHandler
    {
        public ConcurrentQueue<string> Requests { get; } = new();

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var uri = request.RequestUri!;
            Requests.Enqueue(uri.Host);
            Assert.That(request.Headers.UserAgent.ToString(), Does.StartWith("InventoryAPI/1.0"));
            if (uri.Query.Contains("quota", StringComparison.Ordinal)
                || uri.Host == "api.upcitemdb.com" && uri.Query.Contains("rate", StringComparison.Ordinal))
            {
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.TooManyRequests));
            }

            if (uri.Host == "api.upcitemdb.com")
            {
                if (uri.Query.Contains(Creatine, StringComparison.Ordinal) || uri.Query.Contains(Glutamine, StringComparison.Ordinal))
                {
                    return Task.FromResult(Json(new { items = Array.Empty<object>() }));
                }
                if (uri.AbsolutePath.EndsWith("/search", StringComparison.Ordinal))
                {
                    return Task.FromResult(Json(new { items = new object[]
                    {
                        new { title = "SSD Kingston NV3 1 TB", ean = "0" + Ssd },
                        new { title = "Creatina Max 250 g", ean = Creatine }
                    } }));
                }

                return Task.FromResult(Json(new
                {
                    items = new[] { new { title = "SSD Kingston NV3 1 TB", ean = "0" + Ssd, brand = "Kingston" } }
                }));
            }

            if (uri.AbsolutePath.EndsWith(Glutamine, StringComparison.Ordinal))
            {
                return Task.FromResult(Json(new { product = new { code = Glutamine, product_name = "Glutamina Pure L-glutamine" } }));
            }

            var food = new { code = Creatine, product_name = "Creatina Max 250 g", brands = new[] { "xx:max-titanium" },
                product_quantity = 250, product_quantity_unit = "g" };
            return Task.FromResult(uri.Host == "search.openfoodfacts.org"
                ? Json(new { hits = new[] { food } })
                : Json(new { code = Creatine, status = 1, product = food }));
        }

        private static HttpResponseMessage Json<T>(T value) => new() { Content = JsonContent.Create(value) };
    }
}
