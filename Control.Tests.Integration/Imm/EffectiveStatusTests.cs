using System.Net.Http.Json;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Control.Core.Cache;
using Control.Core.Constants;
using Control.Core.DTOs.Imm;
using Control.Core.Entities;
using Control.Core.Interfaces;
using Control.Infrastructure.Data;
using Control.Tests.Integration.Infrastructure;
using Xunit;

namespace Control.Tests.Integration.Imm;

[Collection("Integration")]
public class EffectiveStatusTests : IClassFixture<IntegrationTestFactory>
{
    private readonly IntegrationTestFactory _factory;
    public EffectiveStatusTests(IntegrationTestFactory factory) => _factory = factory;

    [Fact]
    public async Task GetImmList_NoTaskIdleCache_ReturnsNoTask()
    {
        Guid immId;
        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ControlDbContext>();
            var imm = new Core.Entities.Imm
            {
                Name = $"IMM-{Guid.NewGuid():N}",
                TemplateId = _factory.TestTemplateId,
                IsActive = true
            };
            db.Imms.Add(imm);
            await db.SaveChangesAsync();
            immId = imm.Id;

            var cache = scope.ServiceProvider.GetRequiredService<IImmStatusCache>();
            cache.SetStatus(immId, ImmStatus.Idle, DateTime.UtcNow);
        }

        var client = _factory.CreateClient();
        var token = await AuthHelper.GetTokenAsync(client, "test_adjuster", "Adjuster123!");
        AuthHelper.SetBearerToken(client, token!);

        var imms = await client.GetFromJsonAsync<List<ImmDto>>("/api/imm?isActive=true");

        imms.Should().NotBeNull();
        imms!.Single(i => i.Id == immId).EffectiveStatus.Should().Be(EffectiveStatus.NoTask);
    }
}
