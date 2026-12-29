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

/// <summary>BL-77: у архивного ТПА нет открытого простоя — иначе в «Анализе простоев» он набирает 24 ч в сутки.</summary>
[Collection("Integration")]
public class ArchivedImmDowntimeTests : IClassFixture<IntegrationTestFactory>
{
    private readonly IntegrationTestFactory _factory;
    public ArchivedImmDowntimeTests(IntegrationTestFactory factory) => _factory = factory;

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Archiving_ClosesOpenDowntime(bool isAuto)
    {
        var immId = await _factory.CreateFreshImmAsync();
        await SeedDowntimeAsync(immId, isAuto, endedMinutesAgo: null);
        var before = DateTime.UtcNow;

        var resp = await ArchiveAsync(immId);

        resp.StatusCode.Should().Be(HttpStatusCode.NoContent);
        var evt = (await EventsAsync(immId)).Should().ContainSingle().Subject;
        evt.EndTime.Should().NotBeNull();
        evt.EndTime!.Value.Should().BeOnOrAfter(before.AddSeconds(-1)).And.BeOnOrBefore(DateTime.UtcNow.AddSeconds(1));
    }

    [Fact]
    public async Task Archiving_KeepsFinishedDowntime()
    {
        var immId = await _factory.CreateFreshImmAsync();
        await SeedDowntimeAsync(immId, isAuto: false, endedMinutesAgo: 10);
        var before = (await EventsAsync(immId)).Single();

        await ArchiveAsync(immId);

        (await EventsAsync(immId)).Single().EndTime.Should().Be(before.EndTime);
    }

    [Fact]
    public async Task RejectedArchiving_KeepsDowntimeOpen()
    {
        var immId = await _factory.CreateFreshImmAsync();
        await SeedDowntimeAsync(immId, isAuto: false, endedMinutesAgo: null);
        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ControlDbContext>();
            var mold = new Mold
            {
                Name = "M-BL77", FormId = $"FORM-{Guid.NewGuid():N}", Cavities = 2, IsActive = true,
                ProductTypeId = _factory.TestProductTypeId
            };
            db.Molds.Add(mold);
            db.ShiftTasks.Add(new ShiftTask
            {
                ImmId = immId, Mold = mold, ProductId = _factory.TestProductId, PlanQuantity = 100, Cavities = 2,
                PlannedFullCycleSeconds = 60, Status = Core.Enums.TaskStatus.Planned,
                PlannedDate = DateOnly.FromDateTime(DateTime.UtcNow)
            });
            await db.SaveChangesAsync();
        }

        var resp = await ArchiveAsync(immId);

        resp.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await EventsAsync(immId)).Single().EndTime.Should().BeNull();
    }

    [Fact]
    public async Task Start_OnArchivedImm_Conflict()
    {
        var immId = await _factory.CreateFreshImmAsync();
        await ArchiveAsync(immId);
        Guid reasonId;
        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ControlDbContext>();
            var reason = new DowntimeReason { Name = "Нет сырья", Type = "Planned", IsActive = true };
            db.DowntimeReasons.Add(reason);
            await db.SaveChangesAsync();
            reasonId = reason.Id;
        }
        var client = await ClientAsync("test_adjuster", "Adjuster123!");

        var resp = await client.PostAsJsonAsync("/api/downtime/events/downtime/start",
            new StartDowntimeRequestDto { ImmId = immId, ReasonId = reasonId });

        resp.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await resp.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString().Should().Be("immArchived");
        (await EventsAsync(immId)).Should().BeEmpty();
    }

    private async Task<HttpResponseMessage> ArchiveAsync(Guid immId) =>
        await (await ClientAsync("test_manager", "Manager123!")).PutAsJsonAsync($"/api/imm/{immId}", new { isActive = false });

    private async Task<HttpClient> ClientAsync(string login, string password)
    {
        var client = _factory.CreateClient();
        AuthHelper.SetBearerToken(client, (await AuthHelper.GetTokenAsync(client, login, password))!);
        return client;
    }

    private async Task SeedDowntimeAsync(Guid immId, bool isAuto, int? endedMinutesAgo)
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ControlDbContext>();
        db.Events.Add(new Event
        {
            ImmId = immId, EventType = EventType.Downtime, IsAuto = isAuto,
            StartTime = DateTime.UtcNow.AddMinutes(-20),
            EndTime = endedMinutesAgo is { } m ? DateTime.UtcNow.AddMinutes(-m) : null
        });
        await db.SaveChangesAsync();
    }

    private async Task<List<Event>> EventsAsync(Guid immId)
    {
        using var scope = _factory.Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<ControlDbContext>()
            .Events.AsNoTracking().Where(e => e.ImmId == immId).ToListAsync();
    }
}
