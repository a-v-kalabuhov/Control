using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Wintime.Control.Infrastructure.Data;
using Wintime.Control.Tests.Integration.Infrastructure;
using Xunit;

namespace Wintime.Control.Tests.Integration.Imm;

[Collection("Integration")]
public class ImmApiTests : IClassFixture<IntegrationTestFactory>
{
    private readonly IntegrationTestFactory _factory;
    public ImmApiTests(IntegrationTestFactory factory) => _factory = factory;

    private async Task<HttpClient> AdminAsync()
    {
        var client = _factory.CreateClient();
        var token = await AuthHelper.GetTokenAsync(client, "admin", "Admin123!");
        AuthHelper.SetBearerToken(client, token!);
        return client;
    }

    private object Body(Guid? id = null, string? inv = null) => new
    {
        id, name = "ТПА-" + Guid.NewGuid().ToString("N")[..6], inventoryNumber = inv,
        templateId = _factory.TestTemplateId,
    };

    private static async Task<string?> CodeAsync(HttpResponseMessage r) =>
        JsonDocument.Parse(await r.Content.ReadAsStringAsync()).RootElement.TryGetProperty("code", out var c) ? c.GetString() : null;

    [Fact]
    public async Task CreateWithExplicitId_UsesRequestedId()
    {
        var client = await AdminAsync();
        var id = Guid.NewGuid();
        var r = await client.PostAsJsonAsync("/api/imm", Body(id));
        r.StatusCode.Should().Be(HttpStatusCode.Created);
        (await r.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid().Should().Be(id);
    }

    [Fact]
    public async Task CreateWithoutId_GeneratesId()
    {
        var r = await (await AdminAsync()).PostAsJsonAsync("/api/imm", Body());
        r.StatusCode.Should().Be(HttpStatusCode.Created);
        (await r.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid().Should().NotBe(Guid.Empty);
    }

    [Fact]
    public async Task CreateWithEmptyGuid_Returns400() =>
        (await (await AdminAsync()).PostAsJsonAsync("/api/imm", Body(Guid.Empty))).StatusCode
            .Should().Be(HttpStatusCode.BadRequest);

    [Fact]
    public async Task CreateWithUnparsableId_Returns400()
    {
        var r = await (await AdminAsync()).PostAsJsonAsync("/api/imm",
            new { id = "not-a-guid", name = "x", templateId = _factory.TestTemplateId });
        r.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task CreateWithDuplicateActiveOrArchivedId_Returns409()
    {
        var client = await AdminAsync();
        var id = Guid.NewGuid();
        (await client.PostAsJsonAsync("/api/imm", Body(id))).EnsureSuccessStatusCode();
        var dup = await client.PostAsJsonAsync("/api/imm", Body(id));
        dup.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await CodeAsync(dup)).Should().Be("immIdConflict");

        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ControlDbContext>();
            (await db.Imms.FindAsync(id))!.IsActive = false;
            await db.SaveChangesAsync();
        }
        var archived = await client.PostAsJsonAsync("/api/imm", Body(id));
        archived.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await CodeAsync(archived)).Should().Be("immIdConflict");
    }

    [Fact]
    public async Task ConcurrentCreateWithSameId_OnlyOneSucceedsOther409()
    {
        var client = await AdminAsync();
        var id = Guid.NewGuid();
        var results = await Task.WhenAll(Enumerable.Range(0, 2).Select(_ => client.PostAsJsonAsync("/api/imm", Body(id))));
        results.Select(r => r.StatusCode).Should().BeEquivalentTo([HttpStatusCode.Created, HttpStatusCode.Conflict]);
        (await CodeAsync(results.Single(r => r.StatusCode == HttpStatusCode.Conflict))).Should().Be("immIdConflict");
    }

    [Fact]
    public async Task DuplicateInventoryNumber_Returns409InventoryCode()
    {
        var client = await AdminAsync();
        var inv = "INV-" + Guid.NewGuid().ToString("N")[..8];
        (await client.PostAsJsonAsync("/api/imm", Body(inv: inv))).EnsureSuccessStatusCode();
        var dup = await client.PostAsJsonAsync("/api/imm", Body(inv: inv));
        dup.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await CodeAsync(dup)).Should().Be("inventoryNumberConflict");
    }

    [Fact]
    public async Task Update_DoesNotChangeId()
    {
        var client = await AdminAsync();
        var id = Guid.NewGuid();
        (await client.PostAsJsonAsync("/api/imm", Body(id))).EnsureSuccessStatusCode();
        var put = await client.PutAsJsonAsync($"/api/imm/{id}", new
        {
            id = Guid.NewGuid(), name = "Переименован", isActive = true,
        });
        put.IsSuccessStatusCode.Should().BeTrue();
        (await client.GetAsync($"/api/imm/{id}")).StatusCode.Should().Be(HttpStatusCode.OK);
    }
}
