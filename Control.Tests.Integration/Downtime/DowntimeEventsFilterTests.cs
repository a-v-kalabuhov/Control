using System.Net.Http.Json;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Control.Core.DTOs.Downtime;
using Control.Core.Entities;
using Control.Core.Enums;
using Control.Infrastructure.Data;
using Control.Tests.Integration.Infrastructure;
using Xunit;

namespace Control.Tests.Integration.Downtime;

/// <summary>Журнал отбирает простои по пересечению с периодом и умеет «без причины».</summary>
[Collection("Integration")]
public class DowntimeEventsFilterTests : IClassFixture<IntegrationTestFactory>
{
    private static readonly DateTime F = new(2026, 3, 10, 0, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime T = F.AddDays(1);

    private readonly IntegrationTestFactory _factory;
    public DowntimeEventsFilterTests(IntegrationTestFactory factory) => _factory = factory;

    [Fact]
    public Task StartedBefore_EndedInside_Included() => AssertIncludedAsync(F.AddHours(-2), F.AddHours(1), true);

    [Fact]
    public Task StartedBefore_EndedAfter_Included() => AssertIncludedAsync(F.AddHours(-2), T.AddHours(2), true);

    [Fact]
    public Task StartedBefore_StillOpen_Included() => AssertIncludedAsync(F.AddHours(-2), null, true);

    [Fact]
    public Task EndedExactlyAtFrom_Excluded() => AssertIncludedAsync(F.AddHours(-2), F, false);

    [Fact]
    public Task StartedExactlyAtTo_Excluded() => AssertIncludedAsync(T, T.AddHours(1), false);

    [Fact]
    public Task EndedBefore_Excluded() => AssertIncludedAsync(F.AddHours(-3), F.AddHours(-2), false);

    [Fact]
    public Task StartedExactlyAtFrom_Included() => AssertIncludedAsync(F, F.AddHours(1), true);

    /// <summary>Мобильная страница запрашивает только <c>from</c>: ночной простой, начатый вчера, виден сегодня.</summary>
    [Fact]
    public async Task OnlyFrom_ReturnsNightDowntime()
    {
        var immId = await SeedAsync((F.AddHours(-2), F.AddHours(3), null));

        var events = await GetAsync($"immId={immId}&from={Iso(F)}");

        events.Should().ContainSingle();
    }

    [Fact]
    public async Task WithoutReason_ReturnsOnlyNullReason()
    {
        var reasonId = await SeedReasonAsync();
        var immId = await SeedAsync(
            (F.AddHours(1), F.AddHours(2), reasonId),
            (F.AddHours(3), F.AddHours(4), null));
        var period = $"immId={immId}&from={Iso(F)}&to={Iso(T)}";

        var onlyNull = await GetAsync($"{period}&withoutReason=true");
        var explicitFalse = await GetAsync($"{period}&withoutReason=false");
        var absent = await GetAsync(period);

        onlyNull.Should().ContainSingle().Which.ReasonId.Should().BeNull();
        explicitFalse.Should().HaveCount(2);
        absent.Should().HaveCount(2);
    }

    private async Task AssertIncludedAsync(DateTime start, DateTime? end, bool included)
    {
        var immId = await SeedAsync((start, end, null));

        var events = await GetAsync($"immId={immId}&from={Iso(F)}&to={Iso(T)}");

        events.Should().HaveCount(included ? 1 : 0);
    }

    private static string Iso(DateTime value) => value.ToString("yyyy-MM-ddTHH:mm:ssZ");

    private async Task<List<EventDto>> GetAsync(string query)
    {
        var client = _factory.CreateClient();
        AuthHelper.SetBearerToken(client, (await AuthHelper.GetTokenAsync(client, "test_adjuster", "Adjuster123!"))!);
        return (await client.GetFromJsonAsync<List<EventDto>>($"/api/downtime/events?{query}"))!;
    }

    private async Task<Guid> SeedReasonAsync()
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ControlDbContext>();
        var reason = new DowntimeReason { Name = "Нет сырья", Type = "Planned", IsActive = true };
        db.DowntimeReasons.Add(reason);
        await db.SaveChangesAsync();
        return reason.Id;
    }

    private async Task<Guid> SeedAsync(params (DateTime Start, DateTime? End, Guid? ReasonId)[] events)
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ControlDbContext>();
        var imm = new Core.Entities.Imm { Name = $"IMM-{Guid.NewGuid():N}", TemplateId = _factory.TestTemplateId, IsActive = true };
        db.Imms.Add(imm);
        db.Events.AddRange(events.Select(e => new Event
        {
            ImmId = imm.Id,
            EventType = EventType.Downtime,
            StartTime = e.Start,
            EndTime = e.End,
            ReasonId = e.ReasonId
        }));
        await db.SaveChangesAsync();
        return imm.Id;
    }
}
