using System.Net;
using System.Net.Http.Json;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Control.Core.DTOs.UnplannedRun;
using Control.Core.DTOs.Tasks;
using Control.Core.Entities;
using Control.Core.Interfaces;
using Control.Infrastructure.Data;
using Control.Tests.Integration.Infrastructure;
using Xunit;
using EntityTask = Control.Core.Entities.ShiftTask;
using TaskStatus = Control.Core.Enums.TaskStatus;

namespace Control.Tests.Integration.UnplannedRuns;

[Collection("Integration")]
public class AssignTaskTests : IClassFixture<IntegrationTestFactory>
{
    private readonly IntegrationTestFactory _factory;
    public AssignTaskTests(IntegrationTestFactory factory) => _factory = factory;

    private async Task<(Guid runId, Guid taskId, Guid immId, Guid moldId)> SeedEpisodeWithAdjacentTaskAsync()
    {
        var immId = await _factory.CreateFreshImmAsync();
        var start = DateTime.UtcNow.AddMinutes(-20);
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ControlDbContext>();
        var run = new UnplannedRun { ImmId = immId, StartTime = start, ClosedAt = start.AddMinutes(2) };
        db.UnplannedRuns.Add(run);
        // 2 сироты-цикла по 2 гнезда, годные
        db.ImmCycles.Add(new ImmCycle { ImmId = immId, TaskId = null, Cavities = 0, IsSuccessful = true, StartTime = start, EndTime = start.AddSeconds(60), DurationSeconds = 60 });
        db.ImmCycles.Add(new ImmCycle { ImmId = immId, TaskId = null, Cavities = 0, IsSuccessful = true, StartTime = start.AddSeconds(60), EndTime = start.AddSeconds(120), DurationSeconds = 60 });
        var mold = new Mold
        {
            Name = "ПФ ретро-привязки", FormId = $"RETRO-{Guid.NewGuid():N}",
            Cavities = 4, ProductTypeId = _factory.TestProductTypeId
        };
        db.Molds.Add(mold);
        var task = new EntityTask { ImmId = immId, MoldId = mold.Id, ProductId = _factory.TestProductId, PlanQuantity = 50, Cavities = 2, Status = TaskStatus.Setup, IssuedAt = start, PlannedDate = DateOnly.FromDateTime(start), SetupStartedAt = start.AddMinutes(2), PartWeightGrams = 11, RunnerWeightGrams = 1 };
        db.ShiftTasks.Add(task);
        await db.SaveChangesAsync();
        return (run.Id, task.Id, immId, mold.Id);
    }

    [Fact]
    public async Task Assign_backfills_orphan_cycles_and_recomputes_output()
    {
        var (runId, taskId, immId, moldId) = await SeedEpisodeWithAdjacentTaskAsync();
        var client = _factory.CreateClient();
        var token = await AuthHelper.GetTokenAsync(client, "test_manager", "Manager123!");
        AuthHelper.SetBearerToken(client, token!);

        var resp = await client.PostAsJsonAsync($"/api/unplanned-runs/{runId}/assign", new AssignTaskRequestDto { TaskId = taskId });
        resp.StatusCode.Should().Be(HttpStatusCode.OK);

        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ControlDbContext>();
        var cycles = await db.ImmCycles.Where(c => c.ImmId == immId).ToListAsync();
        cycles.Should().OnlyContain(c => c.TaskId == taskId && c.MoldId == moldId);
        cycles.Should().OnlyContain(c => c.Cavities == 2); // рабочая гнёздовость задания, а не максимум ПФ (=4)
        var task = await db.ShiftTasks.FindAsync(taskId);
        task!.ActualQuantity.Should().Be(4); // 2 цикла × 2 гнезда
        task.ActualMaterialWeightGrams.Should().Be(46); // 2 × (2 гнезда × 11 г + литник задания 1 г)
        var run = await db.UnplannedRuns.FindAsync(runId);
        run!.AssignedTaskId.Should().Be(taskId);
        run.AssignedByUserId.Should().NotBeNull();
    }

    [Fact]
    public async Task Task_with_cancelled_setup_cycles_stays_candidate_and_is_assignable()
    {
        var immId = await _factory.CreateFreshImmAsync();
        var moldId = await _factory.CreateFreshMoldAsync();
        var start = DateTime.UtcNow.AddMinutes(-20);
        Guid runId, taskId;
        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ControlDbContext>();
            var schedule = await scope.ServiceProvider.GetRequiredService<IFactoryClock>().GetScheduleAsync();
            var run = new UnplannedRun { ImmId = immId, StartTime = start, ClosedAt = start.AddMinutes(5) };
            db.UnplannedRuns.Add(run);
            // Задание выдано: наладку начинали и отменили (SetupStartedAt сброшен).
            var task = new EntityTask { ImmId = immId, MoldId = moldId, ProductId = _factory.TestProductId, PlanQuantity = 50, Cavities = 2, Status = TaskStatus.Issued, IssuedAt = start, PlannedDate = DateOnly.FromDateTime(schedule.ToLocal(start)) };
            db.ShiftTasks.Add(task);
            db.ImmCycles.Add(new ImmCycle { ImmId = immId, IsSuccessful = true, StartTime = start, EndTime = start.AddSeconds(60), DurationSeconds = 60 });
            // Наладочные циклы: давно до эпизода и один, закрывшийся уже внутри него.
            foreach (var at in new[] { start.AddHours(-2), start.AddMinutes(3) })
                db.ImmCycles.Add(new ImmCycle { ImmId = immId, TaskId = task.Id, MoldId = moldId, Cavities = 2, SetupGoodQuantity = 0, IsSuccessful = true, StartTime = at, EndTime = at.AddSeconds(30), DurationSeconds = 30 });
            await db.SaveChangesAsync();
            (runId, taskId) = (run.Id, task.Id);
        }
        var client = _factory.CreateClient();
        var token = await AuthHelper.GetTokenAsync(client, "test_manager", "Manager123!");
        AuthHelper.SetBearerToken(client, token!);

        var candidates = await client.GetFromJsonAsync<List<TaskCandidateDto>>($"/api/unplanned-runs/{runId}/candidates");
        candidates.Should().ContainSingle(c => c.TaskId == taskId);

        var resp = await client.PostAsJsonAsync($"/api/unplanned-runs/{runId}/assign", new AssignTaskRequestDto { TaskId = taskId });
        resp.StatusCode.Should().Be(HttpStatusCode.OK);

        var episode = (await client.GetFromJsonAsync<List<UnplannedRunDto>>($"/api/unplanned-runs?immId={immId}"))!.Single();
        episode.CycleCount.Should().Be(1);
        episode.EndTime.Should().BeCloseTo(start.AddSeconds(60), TimeSpan.FromMilliseconds(1));
        episode.AvgCycleDuration.Should().Be(60);
    }

    [Fact]
    public async Task Assign_rejects_task_of_other_imm()
    {
        var (runId, _, _, _) = await SeedEpisodeWithAdjacentTaskAsync();
        var otherImm = await _factory.CreateFreshImmAsync();
        Guid otherTaskId;
        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ControlDbContext>();
            var t = new EntityTask { ImmId = otherImm, MoldId = _factory.TestMoldId, ProductId = _factory.TestProductId, PlanQuantity = 10, Cavities = 1, Status = TaskStatus.Issued, IssuedAt = DateTime.UtcNow, PlannedDate = DateOnly.FromDateTime(DateTime.UtcNow) };
            db.ShiftTasks.Add(t);
            await db.SaveChangesAsync();
            otherTaskId = t.Id;
        }
        var client = _factory.CreateClient();
        var token = await AuthHelper.GetTokenAsync(client, "test_manager", "Manager123!");
        AuthHelper.SetBearerToken(client, token!);

        var resp = await client.PostAsJsonAsync($"/api/unplanned-runs/{runId}/assign", new AssignTaskRequestDto { TaskId = otherTaskId });
        resp.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task Reassign_rolls_back_previous_binding()
    {
        var (runId, taskA, immId, moldId) = await SeedEpisodeWithAdjacentTaskAsync();
        var client = _factory.CreateClient();
        var token = await AuthHelper.GetTokenAsync(client, "test_manager", "Manager123!");
        AuthHelper.SetBearerToken(client, token!);
        await client.PostAsJsonAsync($"/api/unplanned-runs/{runId}/assign", new AssignTaskRequestDto { TaskId = taskA });
        // После привязки менеджер исправил вес: накопленный расход A пересчитан с 46 до 90 г.
        // Откат эпизода обязан вычесть ту же массу и не увести A в отрицательный расход.
        var reweight = await client.PutAsJsonAsync($"/api/tasks/{taskA}", new UpdateTaskRequestDto { PartWeightGrams = 22 });
        reweight.StatusCode.Should().Be(HttpStatusCode.NoContent);

        // второе смежное задание того же ТПА
        Guid taskB;
        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ControlDbContext>();
            var run = await db.UnplannedRuns.FindAsync(runId);
            var previousTask = await db.ShiftTasks.FindAsync(taskA);
            previousTask!.Status = TaskStatus.Completed;
            previousTask.CompletedAt = DateTime.UtcNow;
            var t = new EntityTask { ImmId = immId, MoldId = moldId, ProductId = _factory.TestProductId, PlanQuantity = 50, Cavities = 3, Status = TaskStatus.Setup, IssuedAt = run!.StartTime, PlannedDate = DateOnly.FromDateTime(run!.StartTime), SetupStartedAt = run.ClosedAt, PartWeightGrams = 13, RunnerWeightGrams = 1 };
            db.ShiftTasks.Add(t);
            await db.SaveChangesAsync();
            taskB = t.Id;
        }

        var resp = await client.PostAsJsonAsync($"/api/unplanned-runs/{runId}/assign", new AssignTaskRequestDto { TaskId = taskB });
        resp.StatusCode.Should().Be(HttpStatusCode.OK);

        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ControlDbContext>();
            var taskAReloaded = await db.ShiftTasks.FindAsync(taskA);
            taskAReloaded!.ActualQuantity.Should().Be(0, "откат прежней привязки уменьшил выпуск A");
            taskAReloaded.ActualMaterialWeightGrams.Should().Be(0);
            var taskBReloaded = await db.ShiftTasks.FindAsync(taskB);
            taskBReloaded!.ActualQuantity.Should().Be(6);
            taskBReloaded.ActualMaterialWeightGrams.Should().Be(80);

            // Проверка не только агрегата, но и фактических строк циклов: окно эпизода
            // должно быть полностью перепривязано на taskB, а не только сумма ActualQuantity.
            var cycles = await db.ImmCycles.Where(c => c.ImmId == immId).ToListAsync();
            cycles.Should().OnlyContain(c => c.TaskId == taskB);
            cycles.Should().OnlyContain(c => c.MoldId == moldId);
            cycles.Should().OnlyContain(c => c.Cavities == 3); // рабочая гнёздовость целевого задания
        }
    }

    [Fact]
    public async System.Threading.Tasks.Task Assign_waits_for_gate_and_adds_to_output_counted_meanwhile()
    {
        var (runId, taskId, immId, _) = await SeedEpisodeWithAdjacentTaskAsync();
        var client = _factory.CreateClient();
        var token = await AuthHelper.GetTokenAsync(client, "test_manager", "Manager123!");
        AuthHelper.SetBearerToken(client, token!);

        var gate = await Control.Infrastructure.Services.ImmCycleGate.AcquireAsync(immId);
        System.Threading.Tasks.Task<HttpResponseMessage> request;
        try
        {
            request = client.PostAsJsonAsync($"/api/unplanned-runs/{runId}/assign", new AssignTaskRequestDto { TaskId = taskId });
            (await System.Threading.Tasks.Task.WhenAny(request, System.Threading.Tasks.Task.Delay(TimeSpan.FromSeconds(3))))
                .Should().NotBeSameAs(request);
            using var scope = _factory.Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<ControlDbContext>();
            (await db.ShiftTasks.SingleAsync(t => t.Id == taskId)).ActualQuantity = 10;
            await db.SaveChangesAsync();
        }
        finally
        {
            gate.Dispose();
        }

        (await request).StatusCode.Should().Be(HttpStatusCode.OK);
        using var check = _factory.Services.CreateScope();
        var checkDb = check.ServiceProvider.GetRequiredService<ControlDbContext>();
        (await checkDb.ShiftTasks.SingleAsync(t => t.Id == taskId)).ActualQuantity.Should().Be(14);
    }
}
