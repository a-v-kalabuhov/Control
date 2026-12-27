using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Control.Core.DTOs.Downtime;
using Control.Core.Entities;
using Control.Core.Enums;
using Control.Infrastructure.Data;
using Control.Tests.Integration.Infrastructure;
using Xunit;

namespace Control.Tests.Integration.Downtime;

/// <summary>На одном ТПА открыт не более чем один простой: ручная регистрация не создаёт второй записи.</summary>
[Collection("Integration")]
public class ManualDowntimeOverlapTests : IClassFixture<IntegrationTestFactory>
{
    private const string StartUrl = "/api/downtime/events/downtime/start";
    private const string StopUrl = "/api/downtime/events/downtime/stop";

    private readonly IntegrationTestFactory _factory;
    public ManualDowntimeOverlapTests(IntegrationTestFactory factory) => _factory = factory;

    [Fact]
    public async Task Start_WithOpenAutoDowntime_WritesReasonIntoIt()
    {
        var (immId, reasonId) = await SeedAsync(openIsAuto: true);
        var before = (await EventsAsync(immId)).Single();
        var client = await AdjusterAsync();

        var resp = await client.PostAsJsonAsync(StartUrl, new StartDowntimeRequestDto { ImmId = immId, ReasonId = reasonId });

        resp.StatusCode.Should().Be(HttpStatusCode.OK);
        var evt = (await EventsAsync(immId)).Should().ContainSingle().Subject;
        evt.Id.Should().Be(before.Id);
        evt.StartTime.Should().Be(before.StartTime);
        evt.IsAuto.Should().BeTrue();
        evt.EndTime.Should().BeNull();
        evt.ReasonId.Should().Be(reasonId);
        evt.ReasonName.Should().Be("Нет сырья");
    }

    [Fact]
    public async Task Start_WithOpenManualDowntime_Conflict()
    {
        var (immId, reasonId) = await SeedAsync(openIsAuto: false);
        var client = await AdjusterAsync();

        var resp = await client.PostAsJsonAsync(StartUrl, new StartDowntimeRequestDto { ImmId = immId, ReasonId = reasonId });

        resp.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await CodeAsync(resp)).Should().Be("downtimeAlreadyOpen");
        (await EventsAsync(immId)).Should().ContainSingle();
    }

    [Fact]
    public async Task Start_WithoutOpenDowntime_CreatesManual()
    {
        var (immId, reasonId) = await SeedAsync(openIsAuto: null);
        var client = await AdjusterAsync();

        var resp = await client.PostAsJsonAsync(StartUrl, new StartDowntimeRequestDto { ImmId = immId, ReasonId = reasonId });

        resp.StatusCode.Should().Be(HttpStatusCode.OK);
        (await EventsAsync(immId)).Should().ContainSingle().Which.IsAuto.Should().BeFalse();
    }

    [Fact]
    public async Task Stop_AutoDowntime_RequiresConfirmation()
    {
        var (immId, _) = await SeedAsync(openIsAuto: true);
        var client = await AdjusterAsync();

        var refused = await client.PostAsJsonAsync(StopUrl, new StopDowntimeRequestDto { ImmId = immId });

        refused.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await CodeAsync(refused)).Should().Be("autoDowntimeStop");
        (await EventsAsync(immId)).Single().EndTime.Should().BeNull();

        var confirmed = await client.PostAsJsonAsync(StopUrl, new StopDowntimeRequestDto { ImmId = immId, ConfirmAutoStop = true });

        confirmed.StatusCode.Should().Be(HttpStatusCode.OK);
        (await EventsAsync(immId)).Single().EndTime.Should().NotBeNull();
    }

    [Fact]
    public async Task Stop_ManualDowntime_NoConfirmation()
    {
        var (immId, _) = await SeedAsync(openIsAuto: false);
        var client = await AdjusterAsync();

        var resp = await client.PostAsJsonAsync(StopUrl, new StopDowntimeRequestDto { ImmId = immId });

        resp.StatusCode.Should().Be(HttpStatusCode.OK);
        (await EventsAsync(immId)).Single().EndTime.Should().NotBeNull();
    }

    private static async Task<string?> CodeAsync(HttpResponseMessage resp) =>
        (await resp.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString();

    private async Task<HttpClient> AdjusterAsync()
    {
        var client = _factory.CreateClient();
        AuthHelper.SetBearerToken(client, (await AuthHelper.GetTokenAsync(client, "test_adjuster", "Adjuster123!"))!);
        return client;
    }

    private async Task<(Guid ImmId, Guid ReasonId)> SeedAsync(bool? openIsAuto)
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ControlDbContext>();
        var imm = new Core.Entities.Imm { Name = $"IMM-{Guid.NewGuid():N}", TemplateId = _factory.TestTemplateId, IsActive = true };
        var reason = new DowntimeReason { Name = "Нет сырья", Type = "Planned", IsActive = true };
        db.Imms.Add(imm);
        db.DowntimeReasons.Add(reason);
        if (openIsAuto is { } isAuto)
            db.Events.Add(new Event { ImmId = imm.Id, EventType = EventType.Downtime, StartTime = DateTime.UtcNow.AddMinutes(-20), IsAuto = isAuto });
        await db.SaveChangesAsync();
        return (imm.Id, reason.Id);
    }

    private async Task<List<Event>> EventsAsync(Guid immId)
    {
        using var scope = _factory.Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<ControlDbContext>()
            .Events.AsNoTracking().Where(e => e.ImmId == immId).ToListAsync();
    }
}
