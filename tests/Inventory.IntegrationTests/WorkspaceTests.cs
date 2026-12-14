using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using NUnit.Framework;

namespace Inventory.IntegrationTests;

[TestFixture,Category("PostgreSQL")]
public sealed class WorkspaceTests
{
    [Test]
    public async Task RecoveryCodeCanOnlyBeUsedOnce()
    {
        using var factory = new InventoryApiFactory();
        using var app = PostgresIntegrationTests.WithRuntimeConnection(factory,
            PostgresIntegrationTests.GetTestConnection("InventoryTest","inventory_test_app"));
        using var owner = await StockFlowTests.CreateOwnerAsync(app);
        var issue = await owner.PostAsJsonAsync("/api/recovery/issue",new { password = "synthetic-stock-password" });
        var code = (await issue.EnsureSuccessStatusCode().Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString();
        owner.DefaultRequestHeaders.Authorization = null;
        var reset = new { code, replacement = Guid.NewGuid().ToString() };
        (await owner.PostAsJsonAsync("/api/recovery/redeem",reset)).EnsureSuccessStatusCode();
        Assert.That((await owner.PostAsJsonAsync("/api/recovery/redeem",reset)).StatusCode,Is.EqualTo(HttpStatusCode.BadRequest));
    }

    [TestCase("Viewer",false,false,false)]
    [TestCase("Operator",true,true,false)]
    [TestCase("Manager",true,true,true)]
    public async Task WorkspaceOnlyAfterAcceptance(string role,bool create,bool move,bool financial)
    {
        using var factory = new InventoryApiFactory();
        using var app = PostgresIntegrationTests.WithRuntimeConnection(factory,
            PostgresIntegrationTests.GetTestConnection("InventoryTest","inventory_test_app"));
        var email = $"team-{Guid.NewGuid():N}@example.test";
        using var owner = await StockFlowTests.CreateOwnerAsync(app);
        using var member = await StockFlowTests.CreateOwnerAsync(app,email);
        const string team = "/api/operations/team";
        (await owner.PostAsJsonAsync(team,new { email, organization = "Warehouse", role, version = Guid.Empty })).EnsureSuccessStatusCode();
        var invitation = (await member.GetFromJsonAsync<JsonElement>(team))[0];
        var id = invitation.GetProperty("ownerId").GetGuid();
        member.DefaultRequestHeaders.Add("X-Workspace",id.ToString());
        Assert.That((await member.GetAsync("/api/products")).StatusCode,Is.EqualTo(HttpStatusCode.Forbidden));
        member.DefaultRequestHeaders.Remove("X-Workspace");
        (await member.PostAsJsonAsync($"{team}/{id}/accept",invitation.GetProperty("version").GetGuid())).EnsureSuccessStatusCode();
        member.DefaultRequestHeaders.Add("X-Workspace",id.ToString());
        (await owner.PostAsJsonAsync("/api/products",new { name = "Paper" })).EnsureSuccessStatusCode();
        var first = (await member.GetFromJsonAsync<JsonElement>("/api/products")).GetProperty("items")[0];
        Assert.That(first.GetProperty("name").GetString(),Is.EqualTo("Paper"));
        Assert.That((await member.PostAsJsonAsync("/api/products",new { name = "Box" })).IsSuccessStatusCode,Is.EqualTo(create));
        Assert.That((await member.GetAsync("/api/operations/purchases")).IsSuccessStatusCode,Is.EqualTo(financial));
        var money = (await member.GetFromJsonAsync<JsonElement>("/api/operations/summary")).GetProperty("money");
        if (!financial) Assert.That(money.GetArrayLength(),Is.Zero);
        var target = first.GetProperty("id").GetGuid();
        var version = first.GetProperty("version").GetGuid();
        var path = $"/api/stock/{target}/movements";
        if (!financial)
            Assert.That((await member.PostAsJsonAsync(path,new { operationId = Guid.NewGuid(),version,operation="Adjust",amount=5 })).StatusCode,Is.EqualTo(HttpStatusCode.Forbidden));
        Assert.That((await member.PostAsJsonAsync(path,new { operationId = Guid.NewGuid(),version,operation="Add",amount=5 })).IsSuccessStatusCode,Is.EqualTo(move));
        var current = (await owner.GetFromJsonAsync<JsonElement>(team))[0];
        (await owner.PostAsJsonAsync(team,new { email, organization="Warehouse",role="Revoked",version=current.GetProperty("version").GetGuid() })).EnsureSuccessStatusCode();
        Assert.That((await member.GetAsync("/api/products")).StatusCode,Is.EqualTo(HttpStatusCode.Forbidden));
    }

    [Test]
    public async Task CountConflictsAndAllocatedUnitsAreProtected()
    {
        using var factory = new InventoryApiFactory();
        using var app = PostgresIntegrationTests.WithRuntimeConnection(factory,
            PostgresIntegrationTests.GetTestConnection("InventoryTest","inventory_test_app"));
        using var client = await StockFlowTests.CreateOwnerAsync(app);
        var create = await client.PostAsJsonAsync("/api/products",new { name="Box" });
        var item = await create.Content.ReadFromJsonAsync<JsonElement>();
        var productId = item.GetProperty("id").GetGuid();
        var path = $"/api/stock/{productId}/movements";
        async Task<Guid> Version() => (await client.GetFromJsonAsync<JsonElement>($"/api/products/{productId}")).GetProperty("version").GetGuid();
        var countId = Guid.NewGuid();
        (await client.PostAsJsonAsync("/api/operations/counts",new {operationId=countId,productId,version=await Version(),count=4,reason="Audit"})).EnsureSuccessStatusCode();
        (await client.PostAsJsonAsync(path,new {operationId=Guid.NewGuid(),version=await Version(),operation="Add",amount=10})).EnsureSuccessStatusCode();
        Assert.That((await client.PostAsJsonAsync($"/api/operations/counts/{countId}/Approve",new {})).StatusCode,Is.EqualTo(HttpStatusCode.PreconditionFailed));
        const string positions="/api/operations/positions";
        (await client.PostAsJsonAsync(positions,new {operationId=Guid.NewGuid(),productId,version=await Version(),action="Allocate",quantity=7,warehouse="A",lot="Batch"})).EnsureSuccessStatusCode();
        Assert.That((await client.PostAsJsonAsync(path,new {operationId=Guid.NewGuid(),version=await Version(),operation="Remove",amount=4})).StatusCode,Is.EqualTo(HttpStatusCode.Conflict));
        var source=(await client.GetFromJsonAsync<JsonElement>(positions))[0].GetProperty("position").GetProperty("id").GetGuid();
        (await client.PostAsJsonAsync(positions,new {operationId=Guid.NewGuid(),productId,version=await Version(),action="Reserve",quantity=3,source})).EnsureSuccessStatusCode();
        Assert.That((await client.PostAsJsonAsync(positions,new {operationId=Guid.NewGuid(),productId,version=await Version(),action="Transfer",quantity=5,source,warehouse="B"})).StatusCode,Is.EqualTo(HttpStatusCode.Conflict));
        (await client.PostAsJsonAsync(positions,new {operationId=Guid.NewGuid(),productId,version=await Version(),action="Transfer",quantity=4,source,warehouse="B"})).EnsureSuccessStatusCode();
        var lots = await client.GetFromJsonAsync<JsonElement>(positions);
        Assert.That(lots.EnumerateArray().Sum(x=>x.GetProperty("position").GetProperty("quantity").GetInt32()),Is.EqualTo(7));
    }
}
