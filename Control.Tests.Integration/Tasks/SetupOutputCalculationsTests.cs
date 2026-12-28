using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Control.Core.DTOs.Imm;
using Control.Core.DTOs.Mold;
using Control.Core.DTOs.Order;
using Control.Core.DTOs.Report;
using Control.Core.DTOs.Tasks;
using Control.Core.DTOs.UnplannedRun;
using Control.Core.Entities;
using Control.Core.Enums;
using Control.Core.Interfaces;
using Control.Infrastructure.Data;
using Control.Tests.Integration.Infrastructure;
using Xunit;
using Task = System.Threading.Tasks.Task;
using TaskStatus = Control.Core.Enums.TaskStatus;

namespace Control.Tests.Integration.Tasks;

/// <summary>BL-21: наладочные циклы в отчётах, ресурсе ПФ и средних.</summary>
[Collection("Integration")]
public class SetupOutputCalculationsTests : IClassFixture<IntegrationTestFactory>
{
    // Прошлая дата; часы 08–12Z попадают в те же локальные сутки завода.
    private static readonly DateTime Day = new(2025, 5, 20, 0, 0, 0, DateTimeKind.Utc);

    private readonly IntegrationTestFactory _factory;
    public SetupOutputCalculationsTests(IntegrationTestFactory factory) => _factory = factory;

    private sealed record Seeded(Guid ImmId, Guid MoldId, Guid TaskId, Guid OrderId);

    private async Task<HttpClient> ClientAsync()
    {
        var client = _factory.CreateClient();
        var token = await AuthHelper.GetTokenAsync(client, "test_manager", "Manager123!");
        AuthHelper.SetBearerToken(client, token!);
        return client;
    }

    private static ImmCycle Cycle(ShiftTask task, DateTime start, int durationS, int? setupGood, bool successful = true) => new()
    {
        ImmId = task.ImmId, TaskId = task.Id, MoldId = task.MoldId, Cavities = 4, SetupGoodQuantity = setupGood,
        StartTime = start, EndTime = start.AddSeconds(durationS), DurationSeconds = durationS, IsSuccessful = successful
    };

    /// <summary>
    /// 2 наладочных цикла по 90 с (годных 1 и 0), 2 производственных по 30 с и 1 аварийный; все по 4 гнезда.
    /// </summary>
    private async Task<Seeded> SeedAsync(int extraProductionCycles = 0)
    {
        var immId = await _factory.CreateFreshImmAsync();
        var moldId = await _factory.CreateFreshMoldAsync();

        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ControlDbContext>();
        var order = new Order
        {
            Number = $"BL21-{Guid.NewGuid():N}", ProductId = _factory.TestProductId, Quantity = 100,
            DueDate = Day.AddDays(30), Status = OrderStatus.Active
        };
        db.Orders.Add(order);
        var task = new ShiftTask
        {
            ImmId = immId, MoldId = moldId, ProductId = _factory.TestProductId, OrderId = order.Id,
            PlanQuantity = 100, Cavities = 4, PartWeightGrams = 10, RunnerWeightGrams = 2,
            PlannedFullCycleSeconds = 60, ActualQuantity = 9, DefectQuantity = 2, SetupDefectQuantity = 7,
            Status = TaskStatus.InProgress, PlannedDate = DateOnly.FromDateTime(Day),
            SetupStartedAt = Day.AddHours(8), StartedAt = Day.AddHours(9)
        };
        db.ShiftTasks.Add(task);
        db.ImmCycles.AddRange(
            Cycle(task, Day.AddHours(8).AddMinutes(10), 90, setupGood: 1),
            Cycle(task, Day.AddHours(8).AddMinutes(20), 90, setupGood: 0),
            Cycle(task, Day.AddHours(9).AddMinutes(10), 30, setupGood: null),
            Cycle(task, Day.AddHours(9).AddMinutes(20), 30, setupGood: null),
            Cycle(task, Day.AddHours(9).AddMinutes(30), 300, setupGood: null, successful: false));
        for (var i = 0; i < extraProductionCycles; i++)
            db.ImmCycles.Add(Cycle(task, Day.AddHours(9).AddMinutes(40 + i), 30, setupGood: null));
        await db.SaveChangesAsync();
        return new Seeded(immId, moldId, task.Id, order.Id);
    }

    [Fact]
    public async Task Cavities_recalculation_waits_for_imm_cycle_gate()
    {
        var seed = await SeedAsync();
        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ControlDbContext>();
            await db.Molds.Where(m => m.Id == seed.MoldId)
                .ExecuteUpdateAsync(s => s.SetProperty(m => m.Cavities, 4));
        }
        var client = await ClientAsync();
        var gate = await Control.Infrastructure.Services.ImmCycleGate.AcquireAsync(seed.ImmId);
        Task<HttpResponseMessage> request;
        try
        {
            request = client.PutAsJsonAsync($"/api/tasks/{seed.TaskId}",
                new UpdateTaskRequestDto { Cavities = 2, RecalculateOutput = true });
            (await Task.WhenAny(request, Task.Delay(TimeSpan.FromSeconds(3)))).Should().NotBeSameAs(request);
        }
        finally
        {
            gate.Dispose();
        }

        (await request).StatusCode.Should().Be(HttpStatusCode.NoContent);
    }

    [Fact]
    public async Task DailyReport_counts_good_setup_parts_and_charges_all_parts()
    {
        var seed = await SeedAsync();
        var client = await ClientAsync();

        var report = await client.GetFromJsonAsync<DailyReportDto>(
            $"/api/reports/daily?date={Day:yyyy-MM-dd}&immId={seed.ImmId}");

        var item = report!.ImmData.Should().ContainSingle().Subject;
        item.ActualQuantity.Should().Be(9);
        item.CycleCount.Should().Be(4);
        item.RawMaterialKg.Should().Be(0.168m); // 16 деталей × 10 г + 4 литника × 2 г
    }

    [Fact]
    public async Task MoldResource_counts_every_cycle()
    {
        var seed = await SeedAsync();
        var client = await ClientAsync();

        (await client.GetFromJsonAsync<MoldDto>($"/api/molds/{seed.MoldId}"))!.TotalCycles.Should().Be(5);
        (await client.GetFromJsonAsync<List<MoldDto>>("/api/molds"))!
            .Single(m => m.Id == seed.MoldId).TotalCycles.Should().Be(5);

        var period = $"dateFrom={Day:yyyy-MM-dd}&dateTo={Day:yyyy-MM-dd}";
        var web = new JsonSerializerOptions(JsonSerializerDefaults.Web);

        var molds = (await client.GetFromJsonAsync<JsonElement>($"/api/reports/assets?{period}&reportType=Molds"))
            .GetProperty("moldData").Deserialize<List<AssetsMoldItemDto>>(web)!
            .Single(m => m.MoldId == seed.MoldId);
        molds.TotalCycles.Should().Be(5);
        molds.AllTimeTotalCycles.Should().Be(5);

        var byImm = (await client.GetFromJsonAsync<JsonElement>($"/api/reports/assets?{period}&reportType=MoldsByImm"))
            .GetProperty("moldsByImmData").Deserialize<List<AssetsMoldByImmItemDto>>(web)!
            .Single(m => m.MoldId == seed.MoldId);
        byImm.TotalCycles.Should().Be(5);
        byImm.AllTimeTotalCycles.Should().Be(5);
        byImm.ImmBreakdown.Should().ContainSingle().Which.TotalCycles.Should().Be(5);
    }

    [Fact]
    public async Task TaskResults_exclude_setup_cycles_and_show_setup_defect()
    {
        var seed = await SeedAsync();
        var client = await ClientAsync();

        var result = (await client.GetFromJsonAsync<TaskResultsDto>($"/api/tasks/{seed.TaskId}/results"))!;

        result.Cycles!.Count.Should().Be(2);
        result.Output!.SetupDefectQuantity.Should().Be(7);
        result.Output.GoodQuantity.Should().Be(7);
    }

    [Fact]
    public async Task Averages_exclude_setup_cycles()
    {
        // Средний цикл итогов и прогноза считается от трёх производственных циклов.
        var seed = await SeedAsync(extraProductionCycles: 1);
        var client = await ClientAsync();

        var result = (await client.GetFromJsonAsync<TaskResultsDto>($"/api/tasks/{seed.TaskId}/results"))!;
        result.Cycles!.AvgFullCycleSeconds.Should().Be(30);

        var imm = (await client.GetFromJsonAsync<List<ImmDto>>("/api/imm"))!.Single(i => i.Id == seed.ImmId);
        imm.AvgCycleTime.Should().Be(30);
        imm.CycleCount.Should().Be(6); // счётчик циклов включает наладочные и аварийный

        using var scope = _factory.Services.CreateScope();
        var forecasts = await scope.ServiceProvider.GetRequiredService<IReleaseForecastService>()
            .CalculateAsync(new[] { seed.TaskId }, DateTime.UtcNow);
        forecasts[seed.TaskId].RatePerHour.Should().Be(480); // 4 гнезда за 30 с
    }

    [Fact]
    public async Task Order_shows_setup_defect_without_subtracting_it_from_good()
    {
        var seed = await SeedAsync();
        var client = await ClientAsync();

        var json = new JsonSerializerOptions(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter() } };
        var details = (await client.GetFromJsonAsync<OrderDetailsDto>($"/api/orders/{seed.OrderId}", json))!;
        var listed = (await client.GetFromJsonAsync<List<OrderDto>>("/api/orders", json))!.Single(o => o.Id == seed.OrderId);

        foreach (var order in new[] { details, listed })
        {
            order.SetupDefectQuantity.Should().Be(7);
            order.GoodQuantity.Should().Be(7); // 9 выпущено − 2 брак
        }
    }

    [Fact]
    public async Task Rollback_of_retro_binding_keeps_setup_cycles()
    {
        var immId = await _factory.CreateFreshImmAsync();
        var moldId = await _factory.CreateFreshMoldAsync();
        var start = DateTime.UtcNow.AddMinutes(-20);
        Guid runId, taskA, taskB, setupCycleId;

        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ControlDbContext>();
            var run = new UnplannedRun { ImmId = immId, StartTime = start, ClosedAt = start.AddMinutes(5) };
            db.UnplannedRuns.Add(run);
            db.ImmCycles.Add(new ImmCycle
            {
                ImmId = immId, IsSuccessful = true, StartTime = start, EndTime = start.AddSeconds(60), DurationSeconds = 60
            });
            ShiftTask NewTask(TaskStatus status) => new()
            {
                ImmId = immId, MoldId = moldId, ProductId = _factory.TestProductId, PlanQuantity = 50, Cavities = 4,
                Status = status, PlannedDate = DateOnly.FromDateTime(start), SetupStartedAt = start.AddMinutes(2),
                CompletedAt = DateTime.UtcNow,
                PartWeightGrams = 10
            };
            var a = NewTask(TaskStatus.Completed);
            var b = NewTask(TaskStatus.Completed);
            db.ShiftTasks.AddRange(a, b);
            var setup = Cycle(a, start.AddMinutes(3), 90, setupGood: 3);
            db.ImmCycles.Add(setup);
            await db.SaveChangesAsync();
            (runId, taskA, taskB, setupCycleId) = (run.Id, a.Id, b.Id, setup.Id);
        }
        var client = await ClientAsync();

        async Task AssignAsync(Guid taskId) =>
            (await client.PostAsJsonAsync($"/api/unplanned-runs/{runId}/assign", new AssignTaskRequestDto { TaskId = taskId }))
                .StatusCode.Should().Be(HttpStatusCode.OK);

        await AssignAsync(taskA);

        var journal = await client.GetFromJsonAsync<List<UnplannedRunDto>>($"/api/unplanned-runs?immId={immId}");
        journal!.Single().AvgCycleDuration.Should().Be(60); // наладочный цикл (90 с) в среднее не входит

        await AssignAsync(taskB);

        using var check = _factory.Services.CreateScope();
        var checkDb = check.ServiceProvider.GetRequiredService<ControlDbContext>();
        var cycle = await checkDb.ImmCycles.SingleAsync(c => c.Id == setupCycleId);
        cycle.TaskId.Should().Be(taskA);
        cycle.MoldId.Should().Be(moldId);
        cycle.Cavities.Should().Be(4);
        cycle.SetupGoodQuantity.Should().Be(3);
        (await checkDb.ShiftTasks.SingleAsync(t => t.Id == taskA)).ActualQuantity.Should().Be(0);
    }

    [Fact]
    public async Task AveragePause_ignores_setup_cycles()
    {
        var seed = await SeedAsync(extraProductionCycles: 1);
        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ControlDbContext>();
            await db.ImmCycles.Where(c => c.TaskId == seed.TaskId)
                .ExecuteUpdateAsync(s => s.SetProperty(c => c.PauseDurationMs,
                    c => c.SetupGoodQuantity != null ? 600_000 : 10_000));
        }
        var client = await ClientAsync();

        var result = (await client.GetFromJsonAsync<TaskResultsDto>($"/api/tasks/{seed.TaskId}/results"))!;
        result.Cycles!.AvgFullCycleSeconds.Should().Be(40); // 30 с цикл + 10 с пауза
        result.SetupDefectQuantity.Should().Be(7); // и при начатом выпуске

        using var forecastScope = _factory.Services.CreateScope();
        var forecasts = await forecastScope.ServiceProvider.GetRequiredService<IReleaseForecastService>()
            .CalculateAsync(new[] { seed.TaskId }, DateTime.UtcNow);
        forecasts[seed.TaskId].RatePerHour.Should().Be(360); // 4 гнезда за 40 с
    }
}
