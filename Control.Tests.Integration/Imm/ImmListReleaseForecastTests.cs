using System.Net.Http.Json;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Control.Core.DTOs.Imm;
using Control.Core.Entities;
using Control.Infrastructure.Data;
using Control.Tests.Integration.Infrastructure;
using Xunit;
using TaskStatus = Control.Core.Enums.TaskStatus;

namespace Control.Tests.Integration.Imm;

/// <summary>BL-32: плитка ТПА — темп и прогноз окончания выпуска по среднему периоду цикла.</summary>
[Collection("Integration")]
public class ImmListReleaseForecastTests : IClassFixture<IntegrationTestFactory>
{
    private readonly IntegrationTestFactory _factory;
    public ImmListReleaseForecastTests(IntegrationTestFactory factory) => _factory = factory;

    private async Task<ImmDto> GetImmFromListAsync(Guid immId)
    {
        var client = _factory.CreateClient();
        var token = await AuthHelper.GetTokenAsync(client, "test_manager", "Manager123!");
        AuthHelper.SetBearerToken(client, token!);
        var list = await client.GetFromJsonAsync<List<ImmDto>>("/api/imm");
        return list!.Single(i => i.Id == immId);
    }

    /// Задание: план 100, факт 40, 2 гнезда, эталон 60 с; три закрытых цикла по 20 с,
    /// паузы 10 с, null, 10 с (среднее 10 с) и один открытый цикл.
    /// <paramref name="successful"/> успешных закрытых циклов и, по запросу, прерванный (900 с, ADR-0041).
    private async Task<Guid> SeedAsync(TaskStatus status, int successful = 3, bool withInterrupted = false)
    {
        var immId = await _factory.CreateFreshImmAsync();
        var t0 = DateTime.UtcNow.AddMinutes(-10);
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ControlDbContext>();
        var mold = new Mold { Name = "M-BL32", FormId = $"FORM-{Guid.NewGuid():N}", Cavities = 4, IsActive = true, ProductTypeId = _factory.TestProductTypeId };
        db.Molds.Add(mold);
        await db.SaveChangesAsync();
        var task = new ShiftTask
        {
            ImmId = immId, MoldId = mold.Id, ProductId = _factory.TestProductId, PlanQuantity = 100, ActualQuantity = 40, Cavities = 2,
            PlannedFullCycleSeconds = 60, Status = status, SetupStartedAt = t0.AddMinutes(-5),
            StartedAt = status == TaskStatus.InProgress ? t0 : null
        };
        db.ShiftTasks.Add(task);
        await db.SaveChangesAsync();
        int?[] pauses = [10_000, null, 10_000];
        for (var i = 0; i < successful; i++)
        {
            var start = t0.AddSeconds(i * 30);
            db.ImmCycles.Add(new ImmCycle
            {
                ImmId = immId, TaskId = task.Id, MoldId = mold.Id, StartTime = start, EndTime = start.AddSeconds(20),
                DurationSeconds = 20, PauseDurationMs = pauses[i], Cavities = 2, IsSuccessful = true
            });
        }
        db.ImmCycles.Add(new ImmCycle
        {
            ImmId = immId, TaskId = task.Id, MoldId = mold.Id, StartTime = t0.AddSeconds(90), EndTime = null,
            PauseDurationMs = 50_000, Cavities = 2, IsSuccessful = true // открытый — в среднее не входит
        });
        if (withInterrupted)
        {
            db.ImmCycles.Add(new ImmCycle
            {
                ImmId = immId, TaskId = task.Id, MoldId = mold.Id, StartTime = t0.AddMinutes(-20), EndTime = t0.AddMinutes(-5),
                DurationSeconds = 900, PauseDurationMs = 400_000, Cavities = 2, IsSuccessful = false
            });
        }
        await db.SaveChangesAsync();
        return immId;
    }

    [Fact]
    public async Task InProgress_task_gets_rate_and_forecast_by_mean_cycle_period()
    {
        var immId = await SeedAsync(TaskStatus.InProgress);
        var before = DateTime.UtcNow;

        var dto = await GetImmFromListAsync(immId);

        // период 20 + 10 = 30 с → 2 × 3600 / 30 = 240 шт/ч; остаток 60 шт = 30 смыканий × 30 с = 900 с
        dto.ReleaseRatePerHour.Should().Be(240m);
        dto.ReleaseForecastAt.Should().NotBeNull();
        dto.ReleaseForecastAt!.Value.Should().BeCloseTo(before.AddSeconds(900), TimeSpan.FromSeconds(30));
    }

    [Fact]
    public async Task Interrupted_cycle_does_not_affect_rate_forecast_and_average()
    {
        var immId = await SeedAsync(TaskStatus.InProgress, withInterrupted: true);

        var dto = await GetImmFromListAsync(immId);

        dto.ReleaseRatePerHour.Should().Be(240m); // как без прерванного: 20 + 10 = 30 с
        dto.AvgCycleTime.Should().Be(20m);
        dto.CycleCount.Should().Be(5); // счётчик считает все: 3 успешных + прерванный + открытый
    }

    [Fact]
    public async Task Interrupted_cycle_does_not_count_towards_minimum_for_mean_period()
    {
        var immId = await SeedAsync(TaskStatus.InProgress, successful: 2, withInterrupted: true);

        var dto = await GetImmFromListAsync(immId);

        // успешных два (< 3) → эталон 60 с: 2 × 3600 / 60 = 120 шт/ч
        dto.ReleaseRatePerHour.Should().Be(120m);
    }

    [Fact]
    public async Task Setup_task_has_no_forecast()
    {
        var immId = await SeedAsync(TaskStatus.Setup);

        var dto = await GetImmFromListAsync(immId);

        dto.ReleaseRatePerHour.Should().BeNull();
        dto.ReleaseForecastAt.Should().BeNull();
    }
}
