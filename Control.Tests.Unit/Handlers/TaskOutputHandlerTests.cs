using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Control.Core.DTOs.Mqtt;
using Control.Infrastructure.Data;
using Control.Infrastructure.Handlers;
using EntityTask = Control.Core.Entities.ShiftTask;
using EntityTaskStatus = Control.Core.Enums.TaskStatus;
using Imm = Control.Core.Entities.Imm;
using ImmCycle = Control.Core.Entities.ImmCycle;
using Mold = Control.Core.Entities.Mold;
using SystemTask = System.Threading.Tasks.Task;

namespace Control.Tests.Unit.Handlers;

public class TaskOutputHandlerTests
{
    private static ControlDbContext CreateDb()
        => new(new DbContextOptionsBuilder<ControlDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);

    [Fact]
    public async SystemTask InProgress_auto_success_increments_actual_quantity_and_material()
    {
        var immId = Guid.NewGuid();
        using var db = CreateDb();
        var mold = new Mold { Name = "M", FormId = Guid.NewGuid().ToString(), Cavities = 2 };
        var product = new Core.Entities.Product
        {
            ProductTypeId = Guid.NewGuid(), Article = "0", Name = "P", FullArticle = "T.0", RunnerWeightGrams = 50m
        };
        var imm = new Imm { Id = immId, Name = "IMM", IsActive = true };
        var task = new EntityTask
        {
            ImmId = immId, MoldId = mold.Id, Mold = mold, ProductId = product.Id, Product = product,
            Imm = imm, PlanQuantity = 1000, Status = EntityTaskStatus.InProgress, PartWeightGrams = 10m,
            RunnerWeightGrams = 5m // считается копия задания, а не вес изделия
        };
        db.AddRange(mold, product, imm, task);
        await db.SaveChangesAsync();

        var cycle = new ImmCycle { ImmId = immId, TaskId = task.Id, MoldId = mold.Id, IsSuccessful = true, Cavities = 2, StartTime = DateTime.UtcNow.AddSeconds(-10), EndTime = DateTime.UtcNow };
        db.ImmCycles.Add(cycle);
        await db.SaveChangesAsync();

        var sut = new TaskOutputHandler(db);
        await sut.HandleAsync(new CompletedCycle(cycle, task, "auto"));

        var reloaded = await db.ShiftTasks.FindAsync(task.Id);
        reloaded!.ActualQuantity.Should().Be(2);
        reloaded.ActualMaterialWeightGrams.Should().Be(2 * 10m + 5m);
    }

    [Fact]
    public async SystemTask Orphan_cycle_does_not_count_output()
    {
        var immId = Guid.NewGuid();
        using var db = CreateDb();
        db.Imms.Add(new Imm { Id = immId, Name = "IMM", IsActive = true });
        await db.SaveChangesAsync();
        var cycle = new ImmCycle { ImmId = immId, TaskId = null, IsSuccessful = true, Cavities = 0, StartTime = DateTime.UtcNow.AddSeconds(-10), EndTime = DateTime.UtcNow };
        db.ImmCycles.Add(cycle);
        await db.SaveChangesAsync();

        var sut = new TaskOutputHandler(db);
        await sut.HandleAsync(new CompletedCycle(cycle, null, "auto")); // не должно бросить
    }

    /// Наладочный цикл задания: гнёзд 2, вес детали 10, литник 5.
    private static async System.Threading.Tasks.Task<(EntityTask Task, ImmCycle Cycle)> SeedSetupCycleAsync(
        ControlDbContext db, EntityTaskStatus status, bool successful = true)
    {
        var immId = Guid.NewGuid();
        var now = DateTime.UtcNow;
        var task = new EntityTask
        {
            ImmId = immId, Status = status, PartWeightGrams = 10m, RunnerWeightGrams = 5m,
            SetupStartedAt = status == EntityTaskStatus.Setup ? now.AddMinutes(-5) : null
        };
        var cycle = new ImmCycle
        {
            ImmId = immId, TaskId = task.Id, IsSuccessful = successful, Cavities = 2, SetupGoodQuantity = 0,
            StartTime = now.AddSeconds(-10), EndTime = now
        };
        db.AddRange(task, cycle);
        await db.SaveChangesAsync();
        return (task, cycle);
    }

    [Fact]
    public async SystemTask Current_setup_cycle_counts_material_only()
    {
        using var db = CreateDb();
        var (task, cycle) = await SeedSetupCycleAsync(db, EntityTaskStatus.Setup);

        await new TaskOutputHandler(db).HandleAsync(new CompletedCycle(cycle, task, "manual"));

        var reloaded = await db.ShiftTasks.SingleAsync();
        reloaded.ActualQuantity.Should().Be(0);
        reloaded.ActualMaterialWeightGrams.Should().Be(25m);
        reloaded.SetupDefectQuantity.Should().Be(0);
    }

    [Fact]
    public async SystemTask Setup_cycle_closed_after_cancel_adds_material_and_defect()
    {
        using var db = CreateDb();
        var (_, cycle) = await SeedSetupCycleAsync(db, EntityTaskStatus.Issued);

        await new TaskOutputHandler(db).HandleAsync(new CompletedCycle(cycle, null, "manual"));

        var reloaded = await db.ShiftTasks.SingleAsync();
        reloaded.ActualQuantity.Should().Be(0);
        reloaded.ActualMaterialWeightGrams.Should().Be(25m);
        reloaded.SetupDefectQuantity.Should().Be(2);
    }

    [Fact]
    public async SystemTask Unsuccessful_setup_cycle_counts_nothing()
    {
        using var db = CreateDb();
        var (_, cycle) = await SeedSetupCycleAsync(db, EntityTaskStatus.Issued, successful: false);

        await new TaskOutputHandler(db).HandleAsync(new CompletedCycle(cycle, null, "alarm"));

        var reloaded = await db.ShiftTasks.SingleAsync();
        reloaded.ActualMaterialWeightGrams.Should().Be(0);
        reloaded.SetupDefectQuantity.Should().Be(0);
    }

    [Fact]
    public async SystemTask Setup_cycle_reloads_stale_tracked_task()
    {
        var options = new DbContextOptionsBuilder<ControlDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options;
        using var db = new ControlDbContext(options);
        var (task, cycle) = await SeedSetupCycleAsync(db, EntityTaskStatus.Setup); // в трекере — Setup

        using (var other = new ControlDbContext(options))
        {
            var cancelled = await other.ShiftTasks.SingleAsync();
            cancelled.CancelSetup();
            cancelled.ActualMaterialWeightGrams = 100m;
            await other.SaveChangesAsync();
        }

        await new TaskOutputHandler(db).HandleAsync(new CompletedCycle(cycle, null, "manual"));

        using var check = new ControlDbContext(options);
        var reloaded = await check.ShiftTasks.SingleAsync(t => t.Id == task.Id);
        reloaded.ActualMaterialWeightGrams.Should().Be(125m);
        reloaded.SetupDefectQuantity.Should().Be(2);
    }

    [Fact]
    public async SystemTask Old_setup_cycle_goes_to_its_task_while_another_is_active()
    {
        using var db = CreateDb();
        var (old, cycle) = await SeedSetupCycleAsync(db, EntityTaskStatus.Issued);
        var active = new EntityTask
        {
            ImmId = old.ImmId, Status = EntityTaskStatus.Setup, PartWeightGrams = 10m,
            SetupStartedAt = cycle.EndTime!.Value.AddMinutes(-1)
        };
        db.ShiftTasks.Add(active);
        await db.SaveChangesAsync();

        await new TaskOutputHandler(db).HandleAsync(new CompletedCycle(cycle, active, "manual"));

        var reloaded = await db.ShiftTasks.SingleAsync(t => t.Id == old.Id);
        reloaded.ActualMaterialWeightGrams.Should().Be(25m);
        reloaded.SetupDefectQuantity.Should().Be(2);
        reloaded.ActualQuantity.Should().Be(0);
        var other = await db.ShiftTasks.SingleAsync(t => t.Id == active.Id);
        other.ActualMaterialWeightGrams.Should().Be(0);
        other.SetupDefectQuantity.Should().Be(0);
    }
}
