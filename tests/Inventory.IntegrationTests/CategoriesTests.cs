using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Json;
using Inventory.API.Contracts;
using Inventory.Application.Categories;
using Inventory.Infrastructure.Persistence;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.Tokens;
using NUnit.Framework;

namespace Inventory.IntegrationTests;

[TestFixture]
public sealed class CategoriesTests
{
    private const string Route = "/api/categories";

    [TestCase(null)]
    [TestCase("invalid.jwt")]
    public async Task Categories_rejects_missing_or_invalid_bearer_token(string? token)
    {
        using var factory = new InventoryApiFactory();
        using var app = PostgresIntegrationTests.WithRuntimeConnection(factory, null);
        using var client = CreateClient(app);
        if (token is not null)
        {
            client.DefaultRequestHeaders.Authorization = new("Bearer", token);
        }

        using var response = await client.GetAsync(Route);
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));
        Assert.That(response.Content.Headers.ContentType?.MediaType, Is.EqualTo("application/problem+json"));

        using var summary = await client.GetAsync($"{Route}/summary");
        Assert.That(summary.StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));
    }

    [Test]
    public async Task Invalid_payloads_pagination_and_preconditions_fail_before_database_access()
    {
        using var factory = new InventoryApiFactory();
        using var app = PostgresIntegrationTests.WithRuntimeConnection(factory, null);
        using var client = CreateClient(app);
        client.DefaultRequestHeaders.Authorization = new("Bearer", SignedTestToken());
        var itemRoute = $"{Route}/{Guid.NewGuid():D}";

        using var missingName = await client.PostAsJsonAsync(Route, new { });
        using var tooLong = await client.PostAsJsonAsync(Route, new { Name = new string('x', 81) });
        using var blankRename = await client.PutAsJsonAsync(itemRoute, new { Name = " " });
        using var missingStatus = await client.PatchAsJsonAsync($"{itemRoute}/status", new { });
        using var nullStatus = await client.PatchAsJsonAsync($"{itemRoute}/status", new { IsActive = (bool?)null });
        using var invalidPage = await client.GetAsync($"{Route}?page=0&pageSize=101");
        using var missingVersion = await client.PutAsJsonAsync(itemRoute, new { Name = "Valid" });
        using var badVersion = await SendAsync(client, HttpMethod.Patch, $"{itemRoute}/status", "W/\"bad\"",
            new { IsActive = false });
        // HttpClient can omit an empty header when forwarding it to TestServer.
        using var emptyVersionBody = new MemoryStream(JsonSerializer.SerializeToUtf8Bytes(new { Name = "Valid" }));
        var emptyVersion = await app.Server.SendAsync(context =>
        {
            context.Request.Scheme = "https";
            context.Request.Host = new("localhost");
            context.Request.Method = "PUT";
            context.Request.Path = itemRoute;
            context.Request.Headers.Authorization = client.DefaultRequestHeaders.Authorization!.ToString();
            context.Request.Headers["If-Match"] = string.Empty;
            context.Request.ContentType = "application/json";
            context.Request.ContentLength = emptyVersionBody.Length;
            context.Request.Body = emptyVersionBody;
        });
        using var multipleVersionsRequest = new HttpRequestMessage(HttpMethod.Put, itemRoute)
        {
            Content = JsonContent.Create(new { Name = "Valid" })
        };
        multipleVersionsRequest.Headers.TryAddWithoutValidation("If-Match",
            new[] { $"\"{Guid.NewGuid():D}\"", $"\"{Guid.NewGuid():D}\"" });
        using var multipleVersions = await client.SendAsync(multipleVersionsRequest);

        foreach (var invalid in new[]
                 {
                     missingName, tooLong, blankRename, missingStatus, nullStatus, invalidPage,
                     badVersion, multipleVersions
                 })
        {
            Assert.That(invalid.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
            Assert.That(invalid.Content.Headers.ContentType?.MediaType, Is.EqualTo("application/problem+json"));
        }
        Assert.That(emptyVersion.Response.StatusCode, Is.EqualTo((int)HttpStatusCode.BadRequest));
        Assert.That(emptyVersion.Response.ContentType, Does.StartWith("application/problem+json"));
        Assert.That(missingVersion.StatusCode, Is.EqualTo(HttpStatusCode.PreconditionRequired));
        Assert.That(missingVersion.Content.Headers.ContentType?.MediaType, Is.EqualTo("application/problem+json"));
        Assert.That(missingVersion.Headers.CacheControl?.NoStore, Is.True);
    }

    [Test]
    public async Task Category_openapi_documents_bearer_pagination_and_optimistic_writes()
    {
        using var factory = new InventoryApiFactory();
        using var app = PostgresIntegrationTests.WithRuntimeConnection(factory, null);
        using var client = CreateClient(app);
        using var response = await client.GetAsync("/openapi/v1.json");
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var paths = json.RootElement.GetProperty("paths");
        var collection = paths.GetProperty(Route);
        var item = paths.GetProperty($"{Route}/{{id}}");
        var status = paths.GetProperty($"{Route}/{{id}}/status").GetProperty("patch");
        var create = collection.GetProperty("post");
        var list = collection.GetProperty("get");
        var get = item.GetProperty("get");
        var edit = item.GetProperty("put");

        foreach (var operation in new[] { create, list, get, edit, status })
        {
            Assert.That(operation.GetProperty("security")[0].TryGetProperty("Bearer", out _), Is.True);
        }

        var names = list.GetProperty("parameters").EnumerateArray().Select(parameter => parameter.GetProperty("name").GetString());
        Assert.That(names, Is.SupersetOf(new[] { "page", "pageSize", "isActive" }));
        Assert.That(create.GetProperty("responses").GetProperty("201").GetProperty("headers")
            .TryGetProperty("Location", out _), Is.True);
        Assert.That(get.GetProperty("responses").GetProperty("200").GetProperty("headers")
            .TryGetProperty("ETag", out _), Is.True);

        foreach (var mutation in new[] { edit, status })
        {
            var header = mutation.GetProperty("parameters").EnumerateArray().Single(parameter =>
                string.Equals(parameter.GetProperty("name").GetString(), "If-Match", StringComparison.OrdinalIgnoreCase));
            Assert.That(header.GetProperty("required").GetBoolean(), Is.True);
            Assert.That(mutation.GetProperty("responses").TryGetProperty("412", out _), Is.True);
            Assert.That(mutation.GetProperty("responses").TryGetProperty("428", out _), Is.True);
        }

        var statusSchema = status.GetProperty("requestBody").GetProperty("content")
            .GetProperty("application/json").GetProperty("schema");
        if (statusSchema.TryGetProperty("$ref", out var reference))
        {
            var name = reference.GetString()!.Split('/')[^1];
            statusSchema = json.RootElement.GetProperty("components").GetProperty("schemas").GetProperty(name);
        }
        Assert.That(statusSchema.GetProperty("required").EnumerateArray().Select(property => property.GetString()),
            Does.Contain("isActive"));
        Assert.That(statusSchema.GetProperty("properties").GetProperty("isActive").GetProperty("type").GetString(),
            Is.EqualTo("boolean"));
    }

    [Test]
    [Category("PostgreSQL")]
    public async Task Categories_are_private_and_the_owner_can_create_and_retrieve_by_location()
    {
        using var factory = new InventoryApiFactory();
        using var app = ConnectTestDatabase(factory);
        using var owner = await CreateOwnerClientAsync(app);
        using var stranger = await CreateOwnerClientAsync(app);

        var empty = await owner.GetFromJsonAsync<CategoryPage>(Route);
        Assert.That(empty!.Items, Is.Empty);
        Assert.That(empty.HasNextPage, Is.False);

        using var creation = await owner.PostAsJsonAsync(Route,
            new { Name = "  Offices ", OwnerId = Guid.NewGuid(), IsActive = false });
        Assert.That(creation.StatusCode, Is.EqualTo(HttpStatusCode.Created));
        var category = (await creation.Content.ReadFromJsonAsync<CategoryItem>())!;
        var uri = $"{Route}/{category.Id:D}";
        Assert.That(creation.Headers.Location?.AbsolutePath, Is.EqualTo(uri));
        Assert.That(category.Name, Is.EqualTo("Offices"));
        Assert.That(category.IsActive, Is.True);

        using var found = await owner.GetAsync(creation.Headers.Location);
        Assert.That(found.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        Assert.That(await found.Content.ReadFromJsonAsync<CategoryItem>(), Is.EqualTo(category));
        Assert.That(found.Headers.ETag?.Tag, Is.EqualTo(creation.Headers.ETag?.Tag));

        using var missing = await owner.GetAsync($"{Route}/{Guid.NewGuid():D}");
        using var otherRead = await stranger.GetAsync(uri);
        using var otherEdit = await SendAsync(stranger, HttpMethod.Put, uri, creation.Headers.ETag!.ToString(),
            new { Name = "Intruder" });
        using var otherStatus = await SendAsync(stranger, HttpMethod.Patch, $"{uri}/status", creation.Headers.ETag.ToString(),
            new { IsActive = false });
        foreach (var inaccessible in new[] { missing, otherRead, otherEdit, otherStatus })
        {
            Assert.That(inaccessible.StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
        }
        Assert.That((await stranger.GetFromJsonAsync<CategoryPage>(Route))!.Items, Is.Empty);
    }

    [Test]
    [Category("PostgreSQL")]
    public async Task Duplicate_name_is_rejected_concurrently_only_within_the_same_owner()
    {
        using var factory = new InventoryApiFactory();
        using var app = ConnectTestDatabase(factory);
        using var owner = await CreateOwnerClientAsync(app);
        using var stranger = await CreateOwnerClientAsync(app);

        var responses = await Task.WhenAll(
            owner.PostAsJsonAsync(Route, new { Name = "Paper" }),
            owner.PostAsJsonAsync(Route, new { Name = "  PAPER  " }));
        using var first = responses[0];
        using var second = responses[1];
        Assert.That(responses.Select(response => response.StatusCode),
            Is.EquivalentTo(new[] { HttpStatusCode.Created, HttpStatusCode.Conflict }));
        Assert.That((await owner.GetFromJsonAsync<CategoryPage>(Route))!.Items, Has.Count.EqualTo(1));

        using var unrelated = await stranger.PostAsJsonAsync(Route, new { Name = "paper" });
        Assert.That(unrelated.StatusCode, Is.EqualTo(HttpStatusCode.Created));

        using var another = await CreateAsync(owner, "Hardware");
        using var rename = await SendAsync(owner, HttpMethod.Put, another.Headers.Location!.AbsolutePath,
            another.Headers.ETag!.ToString(), new { Name = "paper" });
        Assert.That(rename.StatusCode, Is.EqualTo(HttpStatusCode.Conflict));
        using var preserved = await owner.GetAsync(another.Headers.Location);
        Assert.That(preserved.Headers.ETag?.Tag, Is.EqualTo(another.Headers.ETag.Tag));
        Assert.That((await preserved.Content.ReadFromJsonAsync<CategoryItem>())!.Name, Is.EqualTo("Hardware"));
    }

    [Test]
    [Category("PostgreSQL")]
    public async Task Concurrent_rename_and_status_writes_using_the_same_version_do_not_lose_updates()
    {
        using var factory = new InventoryApiFactory();
        using var app = ConnectTestDatabase(factory);
        using var owner = await CreateOwnerClientAsync(app);
        using var creation = await CreateAsync(owner, "Original");
        var uri = creation.Headers.Location!.AbsolutePath;
        var original = creation.Headers.ETag!.ToString();

        var responses = await Task.WhenAll(
            SendAsync(owner, HttpMethod.Put, uri, original, new { Name = "Renamed" }),
            SendAsync(owner, HttpMethod.Patch, $"{uri}/status", original, new { IsActive = false }));
        using var rename = responses[0];
        using var status = responses[1];
        Assert.That(responses.Select(response => response.StatusCode),
            Is.EquivalentTo(new[] { HttpStatusCode.OK, HttpStatusCode.PreconditionFailed }));

        using var beforeRetry = await owner.GetAsync(uri);
        var item = (await beforeRetry.Content.ReadFromJsonAsync<CategoryItem>())!;
        Assert.That(item.Name == "Renamed" ^ !item.IsActive, Is.True);
        Assert.That(beforeRetry.Headers.ETag!.ToString(), Is.Not.EqualTo(original));

        var method = item.IsActive ? HttpMethod.Patch : HttpMethod.Put;
        using var retry = await SendAsync(owner, method, method == HttpMethod.Patch ? $"{uri}/status" : uri,
            beforeRetry.Headers.ETag.ToString(),
            method == HttpMethod.Patch ? new { IsActive = false } : (object)new { Name = "Renamed" });
        Assert.That(retry.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        var final = (await retry.Content.ReadFromJsonAsync<CategoryItem>())!;
        Assert.That(final.Name, Is.EqualTo("Renamed"));
        Assert.That(final.IsActive, Is.False);
    }

    [Test]
    [Category("PostgreSQL")]
    public async Task Database_update_rejects_a_stale_snapshot_already_loaded_by_another_scope()
    {
        using var factory = new InventoryApiFactory();
        using var app = ConnectTestDatabase(factory);
        using var owner = await CreateOwnerClientAsync(app);
        using var creation = await CreateAsync(owner, "Original");
        var item = (await creation.Content.ReadFromJsonAsync<CategoryItem>())!;
        var identity = await owner.GetFromJsonAsync<CurrentUserResponse>("/api/users/me");

        await using var scopeA = app.Services.CreateAsyncScope();
        await using var scopeB = app.Services.CreateAsyncScope();
        var first = scopeA.ServiceProvider.GetRequiredService<ICategoryStore>();
        var second = scopeB.ServiceProvider.GetRequiredService<ICategoryStore>();
        var snapshotA = (await first.FindAsync(identity!.UserId, item.Id, CancellationToken.None))!;
        var snapshotB = (await second.FindAsync(identity.UserId, item.Id, CancellationToken.None))!;
        var expectedVersion = snapshotA.Version;
        Assert.That(snapshotB.Version, Is.EqualTo(expectedVersion));

        snapshotA.Rename("Winning name");
        snapshotB.SetStatus(false);
        Assert.That(await first.TryUpdateAsync(snapshotA, expectedVersion, CancellationToken.None),
            Is.EqualTo(CategoryWriteStatus.Saved));
        Assert.That(await second.TryUpdateAsync(snapshotB, expectedVersion, CancellationToken.None),
            Is.EqualTo(CategoryWriteStatus.VersionMismatch));

        var persisted = (await second.FindAsync(identity.UserId, item.Id, CancellationToken.None))!;
        Assert.Multiple(() =>
        {
            Assert.That(persisted.Name, Is.EqualTo("Winning name"));
            Assert.That(persisted.IsActive, Is.True);
            Assert.That(persisted.Version, Is.EqualTo(snapshotA.Version));
        });
    }

    [Test]
    [Category("PostgreSQL")]
    public async Task Summary_counts_only_the_callers_categories_by_status()
    {
        using var factory = new InventoryApiFactory();
        using var app = ConnectTestDatabase(factory);
        using var owner = await CreateOwnerClientAsync(app);
        using var other = await CreateOwnerClientAsync(app);

        var empty = (await owner.GetFromJsonAsync<CategorySummary>($"{Route}/summary"))!;
        Assert.That(empty, Is.EqualTo(new CategorySummary(0, 0)));

        using var first = await CreateAsync(owner, "One");
        using var second = await CreateAsync(owner, "Two");
        using var foreign = await CreateAsync(other, "Foreign");
        using var deactivate = await SendAsync(owner, HttpMethod.Patch, $"{second.Headers.Location!.AbsolutePath}/status",
            second.Headers.ETag!.ToString(), new { IsActive = false });
        Assert.That(deactivate.StatusCode, Is.EqualTo(HttpStatusCode.OK));

        var summary = (await owner.GetFromJsonAsync<CategorySummary>($"{Route}/summary"))!;
        Assert.That(summary, Is.EqualTo(new CategorySummary(1, 1)));
    }

    [Test]
    [Category("PostgreSQL")]
    public async Task List_is_deterministic_paginated_and_filters_active_status()
    {
        using var factory = new InventoryApiFactory();
        using var app = ConnectTestDatabase(factory);
        using var owner = await CreateOwnerClientAsync(app);
        using var beta = await CreateAsync(owner, "beta");
        using var alpha = await CreateAsync(owner, "Alpha");
        using var gamma = await CreateAsync(owner, "gamma");
        using var deactivate = await SendAsync(owner, HttpMethod.Patch, $"{beta.Headers.Location!.AbsolutePath}/status",
            beta.Headers.ETag!.ToString(), new { IsActive = false });
        Assert.That(deactivate.StatusCode, Is.EqualTo(HttpStatusCode.OK));

        var first = (await owner.GetFromJsonAsync<CategoryPage>($"{Route}?pageSize=2"))!;
        var second = (await owner.GetFromJsonAsync<CategoryPage>($"{Route}?pageSize=2&page=2"))!;
        var inactive = (await owner.GetFromJsonAsync<CategoryPage>($"{Route}?isActive=false"))!;
        var active = (await owner.GetFromJsonAsync<CategoryPage>($"{Route}?isActive=true"))!;
        Assert.Multiple(() =>
        {
            Assert.That(first.Items.Select(item => item.Name), Is.EqualTo(new[] { "Alpha", "beta" }));
            Assert.That(first.HasNextPage, Is.True);
            Assert.That(second.Items.Select(item => item.Name), Is.EqualTo(new[] { "gamma" }));
            Assert.That(second.HasNextPage, Is.False);
            Assert.That(inactive.Items.Select(item => item.Name), Is.EqualTo(new[] { "beta" }));
            Assert.That(active.Items.Select(item => item.Name), Is.EqualTo(new[] { "Alpha", "gamma" }));
        });

        using var reactivate = await SendAsync(owner, HttpMethod.Patch, $"{beta.Headers.Location.AbsolutePath}/status",
            deactivate.Headers.ETag!.ToString(), new { IsActive = true });
        Assert.That(reactivate.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        Assert.That((await reactivate.Content.ReadFromJsonAsync<CategoryItem>())!.IsActive, Is.True);
    }

    [Test]
    [Category("PostgreSQL")]
    public async Task Category_runtime_grants_allow_api_operations_without_owner_changes_or_ddl()
    {
        using var factory = new InventoryApiFactory();
        using var app = ConnectTestDatabase(factory);
        await using var scope = app.Services.CreateAsyncScope();
        var database = scope.ServiceProvider.GetRequiredService<InventoryDbContext>();
        var grantsMatch = await database.Database.SqlQueryRaw<bool>("""
            SELECT current_database() = 'inventory_test' AND current_user = 'inventory_test_app'
                AND has_column_privilege(current_user, 'inventory.categories', 'owner_id', 'SELECT')
                AND has_column_privilege(current_user, 'inventory.categories', 'owner_id', 'INSERT')
                AND NOT has_table_privilege(current_user, 'inventory.categories', 'SELECT')
                AND NOT has_table_privilege(current_user, 'inventory.categories', 'INSERT')
                AND has_column_privilege(current_user, 'inventory.categories', 'name', 'UPDATE')
                AND has_column_privilege(current_user, 'inventory.categories', 'normalized_name', 'UPDATE')
                AND has_column_privilege(current_user, 'inventory.categories', 'is_active', 'UPDATE')
                AND has_column_privilege(current_user, 'inventory.categories', 'version', 'UPDATE')
                AND NOT has_column_privilege(current_user, 'inventory.categories', 'owner_id', 'UPDATE')
                AND NOT has_column_privilege(current_user, 'inventory.categories', 'id', 'UPDATE')
                AND NOT has_table_privilege(current_user, 'inventory.categories', 'DELETE')
                AND NOT has_schema_privilege(current_user, 'inventory', 'CREATE')
                AND NOT has_schema_privilege(current_user, 'inventory_migrations', 'USAGE')
                AND NOT has_database_privilege(current_user, 'inventory_dev', 'CONNECT') AS "Value"
            """).SingleAsync();
        Assert.That(grantsMatch, Is.True);
    }

    private static WebApplicationFactory<Program> ConnectTestDatabase(InventoryApiFactory factory) =>
        PostgresIntegrationTests.WithRuntimeConnection(factory,
            PostgresIntegrationTests.GetTestConnection("InventoryTest", "inventory_test_app"));

    private static HttpClient CreateClient(WebApplicationFactory<Program> app) =>
        app.CreateClient(new() { BaseAddress = new Uri("https://localhost"), AllowAutoRedirect = false });

    private static async Task<HttpClient> CreateOwnerClientAsync(WebApplicationFactory<Program> app)
    {
        var client = CreateClient(app);
        const string password = "synthetic-category-password";
        var email = $"category-{Guid.NewGuid():N}@example.test";
        using var registration = await client.PostAsJsonAsync("/api/users", new { Username = "demo", Email = email, Password = password });
        Assert.That(registration.StatusCode, Is.EqualTo(HttpStatusCode.NoContent));
        using var login = await client.PutAsJsonAsync("/api/users/login", new { Email = email, Password = password });
        Assert.That(login.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        using var json = JsonDocument.Parse(await login.Content.ReadAsStringAsync());
        client.DefaultRequestHeaders.Authorization = new("Bearer", json.RootElement.GetProperty("AccessToken").GetString());
        return client;
    }

    private static async Task<HttpResponseMessage> CreateAsync(HttpClient client, string name)
    {
        var response = await client.PostAsJsonAsync(Route, new { Name = name });
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Created));
        return response;
    }

    private static async Task<HttpResponseMessage> SendAsync(HttpClient client, HttpMethod method, string uri, string tag, object payload)
    {
        using var request = new HttpRequestMessage(method, uri) { Content = JsonContent.Create(payload) };
        request.Headers.TryAddWithoutValidation("If-Match", tag);
        return await client.SendAsync(request);
    }

    private static string SignedTestToken()
    {
        var token = new JwtSecurityToken("InventoryAPI.Tests", "InventoryMobile.Tests",
            [new Claim(JwtRegisteredClaimNames.Sub, Guid.NewGuid().ToString("D"))],
            expires: DateTime.UtcNow.AddMinutes(2),
            signingCredentials: new SigningCredentials(new SymmetricSecurityKey(InventoryApiFactory.SigningKey),
                SecurityAlgorithms.HmacSha256));
        return new JwtSecurityTokenHandler().WriteToken(token);
    }
}
