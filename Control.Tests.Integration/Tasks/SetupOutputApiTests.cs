using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Control.Core.DTOs.Imm;
using Control.Core.DTOs.Mqtt;
using Control.Core.DTOs.Tasks;
using Control.Core.Entities;
using Control.Core.Enums;
using Control.Infrastructure.Data;
using Control.Infrastructure.Handlers;
using Control.Tests.Integration.Infrastructure;
using Xunit;
using Task = System.Threading.Tasks.Task;
using TaskStatus = Control.Core.Enums.TaskStatus;

namespace Control.Tests.Integration.Tasks;

/// <summary>BL-21: завершение наладки задним числом, отмена, закрытие и правка числа годных.</summary>
[Collection("Integration")]
public class SetupOutputApiTests : IClassFixture<IntegrationTestFactory>
{
    private readonly IntegrationTestFactory _factory;
    public SetupOutputApiTests(IntegrationTestFactory factory) => _factory = factory;

    private sealed record Seeded(Guid TaskId, Guid ImmId, Guid MoldId, DateTime SetupStartedAt, List<ImmCycle> Cycles);

    // Целые секунды: значение без потерь проходит через timestamptz и query string.
    private static DateTime Now()
    {
        var now = DateTime.UtcNow;
        return new DateTime(now.Ticks - now.Ticks % TimeSpan.TicksPerSecond, DateTimeKind.Utc);
    }

    private async Task<HttpClient> ClientAsync(string user = "test_adjuster", string password = "Adjuster123!")
    {
        var client = _factory.CreateClient();
        var token = await AuthHelper.GetTokenAsync(client, user, password);
        AuthHelper.SetBearerToken(client, token!);
        return client;
    }

    private Task<HttpClient> ManagerAsync() => ClientAsync("test_manager", "Manager123!");

    /// <summary>Задание в наладке, начатой два часа назад; закрытые циклы по 4 гнезда каждые 10 минут.</summary>
    private async Task<Seeded> SeedSetupAsync(int cycles = 5)
    {
        var immId = await _factory.CreateFreshImmAsync();
        var moldId = await _factory.CreateFreshMoldAsync();
        var started = Now().AddHours(-2);

        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ControlDbContext>();
        var task = new ShiftTask
        {
            ImmId = immId, MoldId = moldId, ProductId = _factory.TestProductId, PlanQuantity = 100, Cavities = 4,
            PartWeightGrams = 10, PlannedFullCycleSeconds = 60, Status = TaskStatus.Setup,
            PersonnelId = _factory.TestAdjusterId, PlannedDate = DateOnly.FromDateTime(DateTime.UtcNow),
            SetupStartedAt = started
        };
        db.ShiftTasks.Add(task);
        var rows = Enumerable.Range(1, cycles)
            .Select(i => SetupCycle(task, started.AddMinutes(10 * i), i))
            .ToList();
        db.ImmCycles.AddRange(rows);
        await db.SaveChangesAsync();
        return new Seeded(task.Id, immId, moldId, started, rows);
    }

    private static ImmCycle SetupCycle(ShiftTask task, DateTime endTime, int number, bool open = false) => new()
    {
        ImmId = task.ImmId, TaskId = task.Id, MoldId = task.MoldId, CycleNumber = number,
        StartTime = endTime.AddSeconds(-60), EndTime = open ? null : endTime,
        DurationSeconds = open ? 0 : 60, Cavities = 4, SetupGoodQuantity = 0, IsSuccessful = true,
        PauseDurationMs = 5000
    };

    private async Task<ImmCycle> AddCycleAsync(Guid taskId, DateTime endTime, int number, bool open = false)
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ControlDbContext>();
        var task = await db.ShiftTasks.SingleAsync(t => t.Id == taskId);
        var cycle = SetupCycle(task, endTime, number, open);
        db.ImmCycles.Add(cycle);
        await db.SaveChangesAsync();
        return cycle;
    }

    private async Task<ShiftTask> TaskAsync(Guid id)
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ControlDbContext>();
        return await db.ShiftTasks.AsNoTracking().SingleAsync(t => t.Id == id);
    }

    private async Task<List<ImmCycle>> CyclesAsync(Guid taskId)
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ControlDbContext>();
        return await db.ImmCycles.AsNoTracking().Where(c => c.TaskId == taskId).OrderBy(c => c.StartTime).ToListAsync();
    }

    /// <summary>Закрывает ранее открытый цикл через конвейер обработки (lastCycle в авто-режиме).</summary>
    private async Task CloseViaHandlerAsync(ImmCycle cycle, DateTime endTime)
    {
        using var scope = _factory.Services.CreateScope();
        var handler = scope.ServiceProvider.GetRequiredService<ICycleProcessingHandler>();
        var data = new MqttTelemetryMessage
        {
            TimestampUtc = endTime,
            Mode = "auto",
            LastCycle = new CompletedCycleSnapshot(cycle.CycleNumber!.Value, cycle.StartTime, endTime, null, null)
        };
        await handler.ProcessAsync(new MqttProcessingContext(
            Guid.NewGuid(), $"control/imm/{cycle.ImmId}/telemetry", "{}", data,
            new ImmDto { Id = cycle.ImmId }, null));
    }

    private static Task<HttpResponseMessage> CompleteAsync(HttpClient client, Guid taskId, object? body = null) =>
        body is null
            ? client.PostAsync($"/api/tasks/{taskId}/complete-setup", null)
            : client.PostAsJsonAsync($"/api/tasks/{taskId}/complete-setup", body);

    private static async Task<SetupSummaryDto> SummaryAsync(HttpClient client, Guid taskId, string? completedAt = null)
    {
        var query = completedAt is null ? "" : $"?completedAt={Uri.EscapeDataString(completedAt)}";
        return (await client.GetFromJsonAsync<SetupSummaryDto>($"/api/tasks/{taskId}/setup-summary{query}"))!;
    }

    private static Task<HttpResponseMessage> SetGoodAsync(HttpClient client, Guid taskId, int good) =>
        client.PutAsJsonAsync($"/api/tasks/{taskId}/setup-good", new { goodQuantity = good });

    [Fact]
    public async Task Complete_without_body_accepts_all_parts()
    {
        var seed = await SeedSetupAsync();
        var client = await ClientAsync();

        (await CompleteAsync(client, seed.TaskId)).StatusCode.Should().Be(HttpStatusCode.OK);

        var task = await TaskAsync(seed.TaskId);
        task.Status.Should().Be(TaskStatus.InProgress);
        task.ActualQuantity.Should().Be(20);
        task.SetupDefectQuantity.Should().Be(0);
        task.StartedAt.Should().BeCloseTo(DateTime.UtcNow, TimeSpan.FromMinutes(1));
    }

    [Fact]
    public async Task Complete_with_good_count_distributes_from_latest()
    {
        var seed = await SeedSetupAsync();
        var client = await ClientAsync();

        (await CompleteAsync(client, seed.TaskId, new { goodQuantity = 11 })).StatusCode.Should().Be(HttpStatusCode.OK);

        var task = await TaskAsync(seed.TaskId);
        task.ActualQuantity.Should().Be(11);
        task.SetupDefectQuantity.Should().Be(9);
        (await CyclesAsync(seed.TaskId)).Select(c => c.SetupGoodQuantity).Should().Equal(0, 0, 3, 4, 4);
    }

    [Fact]
    public async Task Complete_backdated_turns_later_cycles_into_production()
    {
        var seed = await SeedSetupAsync();
        var client = await ClientAsync();
        var completedAt = seed.Cycles[2].EndTime!.Value; // цикл ровно на границе — наладочный

        var summary = await SummaryAsync(client, seed.TaskId, completedAt.ToString("O"));
        summary.Should().Be(new SetupSummaryDto(3, 12, 12, true));

        (await CompleteAsync(client, seed.TaskId, new { completedAt, goodQuantity = 12 }))
            .StatusCode.Should().Be(HttpStatusCode.OK);

        var task = await TaskAsync(seed.TaskId);
        task.StartedAt.Should().Be(completedAt);
        task.ActualQuantity.Should().Be(20);
        task.SetupDefectQuantity.Should().Be(0);
        var cycles = await CyclesAsync(seed.TaskId);
        cycles.Select(c => c.SetupGoodQuantity).Should().Equal(4, 4, 4, null, null);
        cycles.Select(c => c.PauseDurationMs).Should().Equal(5000, 5000, 5000, null, 5000);
    }

    [Fact]
    public async Task Complete_backdated_clears_pause_of_first_closed_cycle_behind_never_closed_one()
    {
        var seed = await SeedSetupAsync();
        var completedAt = seed.Cycles[2].EndTime!.Value;
        // Строка, которая так и не закрылась, начата раньше первого производственного цикла.
        var open = await AddCycleAsync(seed.TaskId, completedAt.AddMinutes(3), 6, open: true);
        var client = await ClientAsync();

        (await CompleteAsync(client, seed.TaskId, new { completedAt })).StatusCode.Should().Be(HttpStatusCode.OK);

        var cycles = await CyclesAsync(seed.TaskId);
        cycles[3].Id.Should().Be(open.Id);
        cycles.Select(c => c.PauseDurationMs).Should().Equal(5000, 5000, 5000, null, null, 5000);
    }

    [Fact]
    public async Task Complete_twice_returns_400_and_keeps_counters()
    {
        var seed = await SeedSetupAsync();
        var client = await ClientAsync();

        var responses = await Task.WhenAll(
            CompleteAsync(client, seed.TaskId, new { goodQuantity = 11 }),
            CompleteAsync(client, seed.TaskId, new { goodQuantity = 11 }));
        responses.Select(r => r.StatusCode).Should()
            .BeEquivalentTo(new[] { HttpStatusCode.OK, HttpStatusCode.BadRequest });
        (await CompleteAsync(client, seed.TaskId)).StatusCode.Should().Be(HttpStatusCode.BadRequest);

        var task = await TaskAsync(seed.TaskId);
        task.ActualQuantity.Should().Be(11);
        task.SetupDefectQuantity.Should().Be(9);
    }

    [Fact]
    public async Task Offset_and_utc_completedAt_give_same_result()
    {
        var utcSeed = await SeedSetupAsync();
        var offsetSeed = await SeedSetupAsync();
        var client = await ClientAsync();

        string Utc(Seeded s) => s.Cycles[2].EndTime!.Value.ToString("yyyy-MM-ddTHH:mm:ss'Z'");
        string Offset(Seeded s) => s.Cycles[2].EndTime!.Value.AddHours(3).ToString("yyyy-MM-ddTHH:mm:ss'+03:00'");

        (await SummaryAsync(client, offsetSeed.TaskId, Offset(offsetSeed)))
            .Should().Be(await SummaryAsync(client, utcSeed.TaskId, Utc(utcSeed)));

        (await CompleteAsync(client, utcSeed.TaskId, new { completedAt = Utc(utcSeed) }))
            .StatusCode.Should().Be(HttpStatusCode.OK);
        (await CompleteAsync(client, offsetSeed.TaskId, new { completedAt = Offset(offsetSeed) }))
            .StatusCode.Should().Be(HttpStatusCode.OK);

        (await TaskAsync(offsetSeed.TaskId)).StartedAt.Should().Be(offsetSeed.Cycles[2].EndTime);
        (await TaskAsync(utcSeed.TaskId)).StartedAt.Should().Be(utcSeed.Cycles[2].EndTime);
        (await CyclesAsync(offsetSeed.TaskId)).Select(c => c.SetupGoodQuantity).Should().Equal(4, 4, 4, null, null);
    }

    [Fact]
    public async Task Complete_without_cycles()
    {
        var seed = await SeedSetupAsync(cycles: 0);
        var client = await ClientAsync();

        (await SummaryAsync(client, seed.TaskId)).Should().Be(new SetupSummaryDto(0, 0, 0, true));
        (await CompleteAsync(client, seed.TaskId, new { goodQuantity = 1 })).StatusCode
            .Should().Be(HttpStatusCode.BadRequest);
        (await TaskAsync(seed.TaskId)).Status.Should().Be(TaskStatus.Setup);
        (await CompleteAsync(client, seed.TaskId)).StatusCode.Should().Be(HttpStatusCode.OK);
        (await TaskAsync(seed.TaskId)).ActualQuantity.Should().Be(0);
    }

    [Fact]
    public async Task Open_cycle_at_completion_counts_once_as_production()
    {
        var seed = await SeedSetupAsync();
        var open = await AddCycleAsync(seed.TaskId, Now(), 6, open: true);
        var client = await ClientAsync();

        (await CompleteAsync(client, seed.TaskId)).StatusCode.Should().Be(HttpStatusCode.OK);
        (await CyclesAsync(seed.TaskId)).Single(c => c.Id == open.Id).SetupGoodQuantity.Should().BeNull();
        (await TaskAsync(seed.TaskId)).ActualQuantity.Should().Be(20);

        await CloseViaHandlerAsync(open, open.StartTime.AddSeconds(90));

        var task = await TaskAsync(seed.TaskId);
        task.ActualQuantity.Should().Be(24);
        task.SetupDefectQuantity.Should().Be(0);
    }

    [Fact]
    public async Task Cancel_then_new_setup_accumulates_defect()
    {
        var seed = await SeedSetupAsync();
        var client = await ClientAsync();

        (await client.PostAsync($"/api/tasks/{seed.TaskId}/cancel-setup", null)).StatusCode.Should().Be(HttpStatusCode.OK);
        (await TaskAsync(seed.TaskId)).SetupDefectQuantity.Should().Be(20);

        (await client.PostAsync($"/api/tasks/{seed.TaskId}/start", null)).StatusCode.Should().Be(HttpStatusCode.OK);
        var restarted = (await TaskAsync(seed.TaskId)).SetupStartedAt!.Value;
        await AddCycleAsync(seed.TaskId, restarted, 6);
        (await SummaryAsync(client, seed.TaskId, restarted.AddMinutes(1).ToString("O")))
            .Should().Be(new SetupSummaryDto(1, 4, 4, true));

        // «Сейчас» принимается и раньше, чем через минуту после старта.
        (await CompleteAsync(client, seed.TaskId, new { goodQuantity = 1 })).StatusCode.Should().Be(HttpStatusCode.OK);

        var task = await TaskAsync(seed.TaskId);
        task.ActualQuantity.Should().Be(1);
        task.SetupDefectQuantity.Should().Be(23);
    }

    [Fact]
    public async Task Cycle_open_at_cancel_is_charged_as_defect_without_unplanned_run()
    {
        var seed = await SeedSetupAsync(cycles: 1);
        var open = await AddCycleAsync(seed.TaskId, Now(), 2, open: true);
        var client = await ClientAsync();

        (await client.PostAsync($"/api/tasks/{seed.TaskId}/cancel-setup", null)).StatusCode.Should().Be(HttpStatusCode.OK);
        var before = await TaskAsync(seed.TaskId);
        before.SetupDefectQuantity.Should().Be(4);

        await CloseViaHandlerAsync(open, open.StartTime.AddSeconds(90));

        var task = await TaskAsync(seed.TaskId);
        task.ActualMaterialWeightGrams.Should().Be(before.ActualMaterialWeightGrams + 40);
        task.SetupDefectQuantity.Should().Be(8);
        task.ActualQuantity.Should().Be(0);
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ControlDbContext>();
        (await db.UnplannedRuns.AnyAsync(r => r.ImmId == seed.ImmId)).Should().BeFalse();
    }

    [Fact]
    public async Task Close_from_setup_moves_all_parts_to_defect()
    {
        var seed = await SeedSetupAsync();
        var manager = await ManagerAsync();

        (await manager.PostAsync($"/api/tasks/{seed.TaskId}/close", null)).StatusCode.Should().Be(HttpStatusCode.OK);

        var task = await TaskAsync(seed.TaskId);
        task.Status.Should().Be(TaskStatus.Closed);
        task.SetupDefectQuantity.Should().Be(20);
        task.ActualQuantity.Should().Be(0);
    }

    [Fact]
    public async Task SetGood_updates_actual_and_defect()
    {
        var seed = await SeedSetupAsync();
        var client = await ClientAsync();
        (await CompleteAsync(client, seed.TaskId, new { goodQuantity = 11 })).EnsureSuccessStatusCode();
        (await SummaryAsync(client, seed.TaskId)).Should().Be(new SetupSummaryDto(5, 20, 11, true));

        (await SetGoodAsync(client, seed.TaskId, 15)).IsSuccessStatusCode.Should().BeTrue();

        var task = await TaskAsync(seed.TaskId);
        task.ActualQuantity.Should().Be(15);
        task.SetupDefectQuantity.Should().Be(5);
        (await CyclesAsync(seed.TaskId)).Select(c => c.SetupGoodQuantity).Should().Equal(0, 3, 4, 4, 4);
        (await SetGoodAsync(client, seed.TaskId, 21)).StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task SetGood_without_value_returns_400_and_keeps_counters()
    {
        var seed = await SeedSetupAsync();
        var client = await ClientAsync();
        (await CompleteAsync(client, seed.TaskId)).EnsureSuccessStatusCode();

        var response = await client.PutAsJsonAsync($"/api/tasks/{seed.TaskId}/setup-good", new { });

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await TaskAsync(seed.TaskId)).ActualQuantity.Should().Be(20);
    }

    [Fact]
    public async Task SetGood_below_defect_returns_400()
    {
        var seed = await SeedSetupAsync();
        var client = await ClientAsync();
        (await CompleteAsync(client, seed.TaskId)).EnsureSuccessStatusCode();
        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ControlDbContext>();
            await db.ShiftTasks.Where(t => t.Id == seed.TaskId)
                .ExecuteUpdateAsync(s => s.SetProperty(t => t.DefectQuantity, 10));
        }

        (await SetGoodAsync(client, seed.TaskId, 9)).StatusCode.Should().Be(HttpStatusCode.BadRequest);

        (await TaskAsync(seed.TaskId)).ActualQuantity.Should().Be(20);
        (await CyclesAsync(seed.TaskId)).Sum(c => c.SetupGoodQuantity).Should().Be(20);
    }

    [Fact]
    public async Task SetGood_after_shift_closed_returns_409()
    {
        var seed = await SeedSetupAsync();
        var client = await ClientAsync();
        (await CompleteAsync(client, seed.TaskId)).EnsureSuccessStatusCode();
        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ControlDbContext>();
            var userId = _factory.TestAdjusterId;
            var day = new ShiftPlanDay { ShiftDate = DateOnly.FromDateTime(seed.SetupStartedAt).AddYears(-1) };
            var item = new ShiftPlanItem
            {
                Day = day, Position = 1, StartAtUtc = seed.SetupStartedAt, EndAtUtc = seed.SetupStartedAt.AddHours(8)
            };
            item.Closure = new ShiftClosure
            {
                State = ShiftClosureState.Closed, CreatedById = userId, ClosedById = userId, ClosedAt = DateTime.UtcNow,
                Entries = { new ShiftClosureEntry { ShiftTaskId = seed.TaskId, ImmId = seed.ImmId, Cavities = 4 } }
            };
            db.ShiftPlanDays.Add(day);
            db.Add(item);
            await db.SaveChangesAsync();
        }

        (await SummaryAsync(client, seed.TaskId)).Should().Be(new SetupSummaryDto(5, 20, 20, false));
        var response = await SetGoodAsync(client, seed.TaskId, 11);

        response.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("message").GetString()
            .Should().NotBeNullOrEmpty();
        (await TaskAsync(seed.TaskId)).ActualQuantity.Should().Be(20);
    }

    [Fact]
    public async Task Cancel_and_good_edit_are_forbidden_for_manager()
    {
        var seed = await SeedSetupAsync();
        var manager = await ManagerAsync();

        (await manager.PostAsync($"/api/tasks/{seed.TaskId}/cancel-setup", null)).StatusCode
            .Should().Be(HttpStatusCode.Forbidden);
        (await SetGoodAsync(manager, seed.TaskId, 1)).StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    /// <summary>BL-85: забытую наладчиком наладку завершает менеджер или админ, выпуск не уходит в брак.</summary>
    [Theory]
    [InlineData("test_manager", "Manager123!")]
    [InlineData("admin", "Admin123!")]
    public async Task Manager_and_admin_complete_forgotten_setup_backdated(string user, string password)
    {
        var seed = await SeedSetupAsync();
        var client = await ClientAsync(user, password);
        var completedAt = seed.Cycles[2].EndTime!.Value;

        (await SummaryAsync(client, seed.TaskId, completedAt.ToString("O")))
            .Should().Be(new SetupSummaryDto(3, 12, 12, true));
        (await CompleteAsync(client, seed.TaskId, new { completedAt, goodQuantity = 5 }))
            .StatusCode.Should().Be(HttpStatusCode.OK);

        var task = await TaskAsync(seed.TaskId);
        task.Status.Should().Be(TaskStatus.InProgress);
        task.StartedAt.Should().Be(completedAt);
        task.ActualQuantity.Should().Be(13); // 5 годных наладки + 2 производственных цикла по 4
        task.SetupDefectQuantity.Should().Be(7);
    }

    /// <summary>Запрос не проходит, пока занят <c>ImmCycleGate</c>; изменения, сделанные за это время, он видит.</summary>
    private static async Task<HttpResponseMessage> WhileGateHeldAsync(Guid immId,
        Func<Task<HttpResponseMessage>> send, Func<Task>? meanwhile = null)
    {
        var gate = await Control.Infrastructure.Services.ImmCycleGate.AcquireAsync(immId);
        Task<HttpResponseMessage> request;
        try
        {
            request = send();
            (await Task.WhenAny(request, Task.Delay(TimeSpan.FromSeconds(3)))).Should().NotBeSameAs(request);
            if (meanwhile != null)
                await meanwhile();
        }
        finally
        {
            gate.Dispose();
        }
        return await request;
    }

    private async Task UpdateTaskRowAsync(Guid taskId, Action<ShiftTask> change)
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ControlDbContext>();
        change(await db.ShiftTasks.SingleAsync(t => t.Id == taskId));
        await db.SaveChangesAsync();
    }

    [Theory]
    [InlineData("complete-setup")]
    [InlineData("cancel-setup")]
    [InlineData("close")]
    [InlineData("setup-good")]
    public async Task Setup_operations_wait_for_imm_cycle_gate(string operation)
    {
        var seed = await SeedSetupAsync();
        var client = operation == "close" ? await ManagerAsync() : await ClientAsync();
        if (operation == "setup-good")
            (await CompleteAsync(client, seed.TaskId)).EnsureSuccessStatusCode();

        var response = await WhileGateHeldAsync(seed.ImmId, () => operation == "setup-good"
            ? SetGoodAsync(client, seed.TaskId, 11)
            : client.PostAsync($"/api/tasks/{seed.TaskId}/{operation}", null));

        response.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task Complete_task_waits_for_gate_and_keeps_output_counted_meanwhile()
    {
        var seed = await SeedSetupAsync();
        var client = await ClientAsync();
        (await CompleteAsync(client, seed.TaskId)).EnsureSuccessStatusCode();

        var response = await WhileGateHeldAsync(seed.ImmId,
            () => client.PostAsJsonAsync($"/api/tasks/{seed.TaskId}/complete", new CompleteTaskRequestDto { DefectQuantity = 22 }),
            () => UpdateTaskRowAsync(seed.TaskId, t => t.ActualQuantity += 4));

        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        var task = await TaskAsync(seed.TaskId);
        task.ActualQuantity.Should().Be(24);
        task.DefectQuantity.Should().Be(22);
    }

    [Fact]
    public async Task Weight_change_waits_for_gate_and_counts_cycles_added_meanwhile()
    {
        var seed = await SeedSetupAsync();
        var client = await ManagerAsync();

        var response = await WhileGateHeldAsync(seed.ImmId,
            () => client.PutAsJsonAsync($"/api/tasks/{seed.TaskId}", new UpdateTaskRequestDto { PartWeightGrams = 20 }),
            async () => await AddCycleAsync(seed.TaskId, Now(), 6));

        response.StatusCode.Should().Be(HttpStatusCode.NoContent, await response.Content.ReadAsStringAsync());
        (await TaskAsync(seed.TaskId)).ActualMaterialWeightGrams.Should().Be(6 * 4 * 20);
    }

    [Fact]
    public async Task Cavities_recalculation_during_setup_leaves_current_setup_unrated()
    {
        var seed = await SeedSetupAsync();
        await UpdateTaskRowAsync(seed.TaskId, t => t.SetupDefectQuantity = 7);
        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ControlDbContext>();
            await db.Molds.Where(m => m.Id == seed.MoldId).ExecuteUpdateAsync(s => s.SetProperty(m => m.Cavities, 4));
        }
        var client = await ManagerAsync();

        var response = await client.PutAsJsonAsync($"/api/tasks/{seed.TaskId}",
            new UpdateTaskRequestDto { Cavities = 2, RecalculateOutput = true });

        response.StatusCode.Should().Be(HttpStatusCode.NoContent, await response.Content.ReadAsStringAsync());
        var task = await TaskAsync(seed.TaskId);
        task.ActualQuantity.Should().Be(0);
        task.SetupDefectQuantity.Should().Be(0); // циклы прошлых наладок отсутствуют, текущая не оценена
        task.ActualMaterialWeightGrams.Should().Be(5 * 2 * 10);
        (await CyclesAsync(seed.TaskId)).Should().OnlyContain(c => c.Cavities == 2);
    }
}
