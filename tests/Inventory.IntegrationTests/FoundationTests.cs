using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using NUnit.Framework;

namespace Inventory.IntegrationTests;

[TestFixture]
public sealed class FoundationTests
{
    private const string DocumentPath = "/openapi/v1.json";

    [Test]
    public async Task Development_redirects_root_to_swagger()
    {
        using var factory = new InventoryApiFactory("Development");
        using var client = CreateClient(factory);

        using var root = await client.GetAsync("/");
        Assert.That(root.StatusCode, Is.EqualTo(HttpStatusCode.Redirect));
        Assert.That(root.Headers.Location?.OriginalString, Is.EqualTo("/swagger"));
    }

    [Test]
    public async Task Development_exposes_the_native_openapi_document()
    {
        using var factory = new InventoryApiFactory("Development");
        using var client = CreateClient(factory);

        using var documentResponse = await client.GetAsync(DocumentPath);
        Assert.That(documentResponse.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        using var document = JsonDocument.Parse(await documentResponse.Content.ReadAsStringAsync());
        var spec = document.RootElement;
        Assert.Multiple(() =>
        {
            Assert.That(spec.GetProperty("info").GetProperty("title").GetString(), Is.EqualTo("InventoryAPI"));
            Assert.That(spec.GetProperty("info").GetProperty("version").GetString(), Is.EqualTo("v1"));
            Assert.That(spec.GetProperty("paths").GetProperty("/health").GetProperty("get")
                .GetProperty("responses").TryGetProperty("200", out _), Is.True);
            Assert.That(spec.GetProperty("components").GetProperty("securitySchemes")
                .GetProperty("Bearer").GetProperty("scheme").GetString(), Is.EqualTo("bearer"));
        });
    }

    [Test]
    public async Task Development_swagger_uses_the_native_openapi_document()
    {
        using var factory = new InventoryApiFactory("Development");
        using var client = CreateClient(factory);

        using var swagger = await client.GetAsync("/swagger/index.html");
        Assert.That(swagger.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        Assert.That(await swagger.Content.ReadAsStringAsync(), Does.Contain("src=\"index.js\""));

        using var swaggerScript = await client.GetAsync("/swagger/index.js");
        Assert.That(swaggerScript.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        var config = Regex.Match(await swaggerScript.Content.ReadAsStringAsync(),
            @"(?m)^\s*var configObject = (.+);\r?$");
        Assert.That(config.Success, Is.True, "Swagger UI initialization should contain its configuration.");
        using var swaggerOptions = JsonDocument.Parse(config.Groups[1].Value);
        var swaggerDocumentPaths = swaggerOptions.RootElement.GetProperty("urls").EnumerateArray()
            .Select(item => item.GetProperty("url").GetString());
        Assert.That(swaggerDocumentPaths, Is.EqualTo(new[] { DocumentPath }));
    }

    [Test]
    public async Task Development_scalar_resolves_the_native_openapi_document()
    {
        using var factory = new InventoryApiFactory("Development");
        using var client = CreateClient(factory);

        var pageUri = new Uri(client.BaseAddress!, "/scalar/v1");
        using var scalar = await client.GetAsync(pageUri);
        Assert.That(scalar.StatusCode, Is.EqualTo(HttpStatusCode.OK));

        var html = await scalar.Content.ReadAsStringAsync();
        Assert.That(html, Does.Contain("from './scalar.aspnetcore.js'"));
        var initialization = Regex.Match(html,
            """(?s)\binitialize\(\s*'(?<path>[^']*)'\s*,\s*(?:true|false)\s*,\s*(?<config>\{.*?\})\s*,\s*'(?<module>[^']*)'\s*\)""");
        Assert.That(initialization.Success, Is.True, "Scalar should pass JSON configuration to its initializer.");
        Assert.That(initialization.Groups["module"].Value, Is.Empty, "A custom module could override the sources.");

        using var config = JsonDocument.Parse(initialization.Groups["config"].Value);
        var sources = config.RootElement.GetProperty("sources");
        Assert.That(sources.GetArrayLength(), Is.EqualTo(1));
        var schemes = config.RootElement.GetProperty("authentication").GetProperty("preferredSecurityScheme");
        Assert.That(schemes.EnumerateArray().Select(scheme => scheme.GetString()), Is.EqualTo(new[] { "Bearer" }));

        // The Scalar ASP.NET Core initializer removes the decoded route suffix before resolving relative sources.
        var suffix = Uri.UnescapeDataString(initialization.Groups["path"].Value);
        var basePath = suffix.Length > 0 && pageUri.AbsolutePath.EndsWith(suffix, StringComparison.Ordinal)
            ? pageUri.AbsolutePath[..^suffix.Length]
            : string.Empty;
        var sourceUri = new Uri(new Uri(pageUri, $"{basePath}/"), sources[0].GetProperty("url").GetString()!);
        Assert.That(sourceUri, Is.EqualTo(new Uri(pageUri, DocumentPath)));
    }

    [TestCase("/")]
    [TestCase("/openapi/v1.json")]
    [TestCase("/swagger/index.html")]
    [TestCase("/swagger/index.js")]
    [TestCase("/scalar/v1")]
    public async Task Production_hides_development_routes(string route)
    {
        using var factory = new InventoryApiFactory("Production");
        using var client = CreateClient(factory);
        using var response = await client.GetAsync(route);
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
        Assert.That(response.Content.Headers.ContentType?.MediaType, Is.EqualTo("application/problem+json"));
    }

    [Test]
    public async Task Health_returns_structured_status()
    {
        using var factory = new InventoryApiFactory("Production");
        using var client = CreateClient(factory);
        using var response = await client.GetAsync("/health");
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.That(json.RootElement.GetProperty("status").GetString(), Is.EqualTo("Healthy"));
    }

    [TestCase(5080, 7080)]
    [TestCase(5081, 7081)]
    [TestCase(5082, 7443)]
    public async Task Http_redirect_uses_the_configured_Kestrel_https_port(int httpPort, int httpsPort)
    {
        using var factory = new InventoryApiFactory("Production");
        using var configuredFactory = factory.WithWebHostBuilder(builder =>
            builder.ConfigureAppConfiguration((_, configuration) =>
                configuration.AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["Kestrel:Endpoints:Http:Url"] = $"http://localhost:{httpPort}",
                    ["Kestrel:Endpoints:Https:Url"] = $"https://localhost:{httpsPort}"
                })));
        using var client = configuredFactory.CreateClient(new()
        {
            BaseAddress = new Uri($"http://localhost:{httpPort}"),
            AllowAutoRedirect = false
        });

        using var response = await client.GetAsync("/health");
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.TemporaryRedirect));
        Assert.That(response.Headers.Location, Is.EqualTo(new Uri($"https://localhost:{httpsPort}/health")));
    }

    [Test]
    public async Task Unhealthy_check_returns_problem_details_without_check_details()
    {
        using var factory = new InventoryApiFactory("Production");
        using var unhealthyFactory = factory.WithWebHostBuilder(builder => builder.ConfigureServices(services =>
        {
            services.AddHealthChecks().AddCheck("synthetic-failure",
                () => HealthCheckResult.Unhealthy("Synthetic internal detail"));
        }));
        using var client = CreateClient(unhealthyFactory);

        using var response = await client.GetAsync("/health");
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.ServiceUnavailable));
        Assert.That(response.Content.Headers.ContentType?.MediaType, Is.EqualTo("application/problem+json"));
        Assert.That(await response.Content.ReadAsStringAsync(), Does.Not.Contain("Synthetic internal detail"));
    }

    private static HttpClient CreateClient(WebApplicationFactory<Program> factory) => factory.CreateClient(new()
    {
        BaseAddress = new Uri("https://localhost"),
        AllowAutoRedirect = false
    });
}
