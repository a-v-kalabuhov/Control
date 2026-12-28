using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using NSubstitute;
using Control.Core.Constants;
using Control.Core.DTOs.Mqtt;
using Control.Core.Enums;
using Control.Core.Interfaces;
using Control.Infrastructure.Data;
using Control.Infrastructure.Handlers;
using Control.Shared.Settings;
using Control.Tests.Unit.Helpers;
using EntityTask = Control.Core.Entities.ShiftTask;
using EntityTaskStatus = Control.Core.Enums.TaskStatus;
using ImmStatusHistory = Control.Core.Entities.ImmStatusHistory;
using Imm = Control.Core.Entities.Imm;
using Mold = Control.Core.Entities.Mold;
using SystemTask = System.Threading.Tasks.Task;

namespace Control.Tests.Unit.Handlers;

public class CycleProcessingHandlerTests
{
    private static ControlDbContext CreateDb()
        => new(new DbContextOptionsBuilder<ControlDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);

    private sealed class ThrowingHandler : ICycleHandler
    {
        public bool Called { get; private set; }
        public SystemTask HandleAsync(CompletedCycle cycle, CancellationToken ct = default)
        {
            Called = true;
            throw new InvalidOperationException("boom");
        }
    }

    private sealed class SpyHandler : ICycleHandler
    {
        public bool Called { get; private set; }
        public SystemTask HandleAsync(CompletedCycle cycle, CancellationToken ct = default)
        {
            Called = true;
            return SystemTask.CompletedTask;
        }
    }

    private static readonly IOptions<DowntimeSettings> Downtime =
        Options.Create(new DowntimeSettings { IdleThresholdSeconds = 900 });

    private static readonly DateTime T0 = new(2026, 10, 14, 10, 0, 0, DateTimeKind.Utc);

    /// Полный цикл #1 [T0, T0+12s], затем открытие цикла #2 в момент start2.
    private static async SystemTask RunTwoCyclesAsync(CycleProcessingHandler sut, Guid immId, DateTime start2)
    {
        await sut.ProcessAsync(MakeContext(immId, "auto", currentCycle: new CycleSnapshot(1, T0, null, null)));
        await sut.ProcessAsync(MakeContext(immId, "auto",
            lastCycle: new CompletedCycleSnapshot(1, T0, T0.AddSeconds(12), null, null)));
        await sut.ProcessAsync(MakeContext(immId, "auto", currentCycle: new CycleSnapshot(2, start2, null, null)));
    }

    private static CycleProcessingHandler MakeSut(ControlDbContext db)
        => new(db, new Control.Infrastructure.Services.CycleTracker(), [],
            NullLogger<CycleProcessingHandler>.Instance, Downtime);

    [Fact]
    public async SystemTask Opened_cycle_gets_pause_after_previous_cycle()
    {
        var immId = Guid.NewGuid();
        using var db = CreateDb();
        db.Imms.Add(new Imm { Id = immId, Name = "IMM", IsActive = true });
        db.ImmStatusHistory.Add(new ImmStatusHistory { ImmId = immId, Status = ImmStatus.Auto, ChangedAt = T0.AddMinutes(-1) });
        await db.SaveChangesAsync();
        var sut = MakeSut(db);

        await RunTwoCyclesAsync(sut, immId, start2: T0.AddSeconds(17));

        var first = await db.ImmCycles.SingleAsync(c => c.CycleNumber == 1);
        var second = await db.ImmCycles.SingleAsync(c => c.CycleNumber == 2);
        first.PauseDurationMs.Should().BeNull("предыдущего цикла нет");
        second.PauseDurationMs.Should().Be(5000);
    }

    [Fact]
    public async SystemTask Pause_is_null_when_imm_was_idle_between_cycles()
    {
        var immId = Guid.NewGuid();
        using var db = CreateDb();
        db.Imms.Add(new Imm { Id = immId, Name = "IMM", IsActive = true });
        db.ImmStatusHistory.AddRange(
            new ImmStatusHistory { ImmId = immId, Status = ImmStatus.Auto, ChangedAt = T0.AddMinutes(-1), EndedAt = T0.AddSeconds(20) },
            new ImmStatusHistory { ImmId = immId, Status = ImmStatus.Idle, ChangedAt = T0.AddSeconds(20), EndedAt = T0.AddSeconds(40) },
            new ImmStatusHistory { ImmId = immId, Status = ImmStatus.Auto, ChangedAt = T0.AddSeconds(40) });
        await db.SaveChangesAsync();
        var sut = MakeSut(db);

        await RunTwoCyclesAsync(sut, immId, start2: T0.AddSeconds(60));

        (await db.ImmCycles.SingleAsync(c => c.CycleNumber == 2)).PauseDurationMs.Should().BeNull();
    }

    [Fact]
    public async SystemTask Pause_ignores_status_intervals_outside_the_pause()
    {
        var immId = Guid.NewGuid();
        using var db = CreateDb();
        db.Imms.Add(new Imm { Id = immId, Name = "IMM", IsActive = true });
        db.ImmStatusHistory.AddRange(
            // наладка закончилась до конца цикла #1 — паузу не прерывает
            new ImmStatusHistory { ImmId = immId, Status = ImmStatus.Manual, ChangedAt = T0.AddMinutes(-10), EndedAt = T0.AddSeconds(5) },
            new ImmStatusHistory { ImmId = immId, Status = ImmStatus.Auto, ChangedAt = T0.AddSeconds(5) });
        await db.SaveChangesAsync();
        var sut = MakeSut(db);

        await RunTwoCyclesAsync(sut, immId, start2: T0.AddSeconds(17));

        (await db.ImmCycles.SingleAsync(c => c.CycleNumber == 2)).PauseDurationMs.Should().Be(5000);
    }

    [Fact]
    public async SystemTask Cycle_created_on_sudden_lastCycle_gets_pause()
    {
        var immId = Guid.NewGuid();
        using var db = CreateDb();
        db.Imms.Add(new Imm { Id = immId, Name = "IMM", IsActive = true });
        await db.SaveChangesAsync();
        var sut = MakeSut(db);

        await sut.ProcessAsync(MakeContext(immId, "auto", currentCycle: new CycleSnapshot(1, T0, null, null)));
        await sut.ProcessAsync(MakeContext(immId, "auto",
            lastCycle: new CompletedCycleSnapshot(1, T0, T0.AddSeconds(12), null, null)));
        // currentCycle #2 не видели — сразу lastCycle #2
        await sut.ProcessAsync(MakeContext(immId, "auto",
            lastCycle: new CompletedCycleSnapshot(2, T0.AddSeconds(15), T0.AddSeconds(27), null, null)));

        (await db.ImmCycles.SingleAsync(c => c.CycleNumber == 2)).PauseDurationMs.Should().Be(3000);
    }

    [Fact]
    public async SystemTask Pause_is_measured_from_just_closed_cycle_when_one_message_closes_and_opens()
    {
        var immId = Guid.NewGuid();
        using var db = CreateDb();
        db.Imms.Add(new Imm { Id = immId, Name = "IMM", IsActive = true });
        await db.SaveChangesAsync();
        var sut = MakeSut(db);

        await sut.ProcessAsync(MakeContext(immId, "auto", currentCycle: new CycleSnapshot(1, T0, null, null)));
        await sut.ProcessAsync(MakeContext(immId, "auto",
            lastCycle: new CompletedCycleSnapshot(1, T0, T0.AddSeconds(12), null, null),
            currentCycle: new CycleSnapshot(2, T0.AddSeconds(17), null, null)));

        (await db.ImmCycles.SingleAsync(c => c.CycleNumber == 1)).EndTime.Should().NotBeNull();
        (await db.ImmCycles.SingleAsync(c => c.CycleNumber == 2)).PauseDurationMs.Should().Be(5000);
    }

    [Fact]
    public async SystemTask Pause_is_null_when_previous_cycle_is_still_open()
    {
        var immId = Guid.NewGuid();
        using var db = CreateDb();
        db.Imms.Add(new Imm { Id = immId, Name = "IMM", IsActive = true });
        await db.SaveChangesAsync();
        var sut = MakeSut(db);

        // #1 закрыт, #2 открыт и не закрыт, #3 открыт: предыдущий (#2) ещё открыт → пауза null.
        // Старое правило («последний закрытый цикл» = #1) дало бы 28000 мс от конца #1.
        await sut.ProcessAsync(MakeContext(immId, "auto", currentCycle: new CycleSnapshot(1, T0, null, null)));
        await sut.ProcessAsync(MakeContext(immId, "auto",
            lastCycle: new CompletedCycleSnapshot(1, T0, T0.AddSeconds(12), null, null)));
        await sut.ProcessAsync(MakeContext(immId, "auto", currentCycle: new CycleSnapshot(2, T0.AddSeconds(15), null, null)));
        await sut.ProcessAsync(MakeContext(immId, "auto", currentCycle: new CycleSnapshot(3, T0.AddSeconds(40), null, null)));

        (await db.ImmCycles.SingleAsync(c => c.CycleNumber == 2)).EndTime.Should().BeNull("цикл #2 не закрыт");
        (await db.ImmCycles.SingleAsync(c => c.CycleNumber == 3)).PauseDurationMs.Should().BeNull("предыдущий цикл #2 ещё открыт");
    }

    [Fact]
    public async SystemTask Pause_is_null_when_foreign_status_is_still_open()
    {
        var immId = Guid.NewGuid();
        using var db = CreateDb();
        db.Imms.Add(new Imm { Id = immId, Name = "IMM", IsActive = true });
        db.ImmStatusHistory.Add(new ImmStatusHistory { ImmId = immId, Status = ImmStatus.Idle, ChangedAt = T0.AddSeconds(14) });
        await db.SaveChangesAsync();
        var sut = MakeSut(db);

        await RunTwoCyclesAsync(sut, immId, start2: T0.AddSeconds(17));

        (await db.ImmCycles.SingleAsync(c => c.CycleNumber == 2)).PauseDurationMs.Should().BeNull();
    }

    private static MqttProcessingContext MakeContext(
        Guid immId, string mode,
        CycleSnapshot? currentCycle = null, CompletedCycleSnapshot? lastCycle = null)
    {
        var template = PipelineTestFixtures.MakeTemplate([]);
        var sensors = new Dictionary<string, SignalValue> { ["cycleCounter"] = new("0", Error: false) };
        var message = PipelineTestFixtures.MakeMessage(immId,
            sensors: sensors, mode: mode, currentCycle: currentCycle, lastCycle: lastCycle);
        var device = PipelineTestFixtures.MakeImmDto(immId);
        return PipelineTestFixtures.MakeContext("control/imm/x/telemetry", "{}", data: message, device: device, template: template);
    }

    [Fact]
    public async SystemTask CurrentCycle_opens_immcycle_row_with_null_end_time()
    {
        var immId = Guid.NewGuid();
        using var db = CreateDb();
        db.Imms.Add(new Imm { Id = immId, Name = "IMM", IsActive = true });
        await db.SaveChangesAsync();

        var tracker = new Control.Infrastructure.Services.CycleTracker();
        var sut = new CycleProcessingHandler(db, tracker, [], NullLogger<CycleProcessingHandler>.Instance, Downtime);

        var start = new DateTime(2026, 8, 9, 12, 0, 0, DateTimeKind.Utc);
        var inj = start.AddMilliseconds(800);
        await sut.ProcessAsync(MakeContext(immId, "auto",
            currentCycle: new CycleSnapshot(1, start, inj, Cushion: 5.0m)));

        var cycle = await db.ImmCycles.SingleAsync();
        cycle.StartTime.Should().Be(start);
        cycle.EndTime.Should().BeNull("цикл ещё не завершён");
        cycle.CycleNumber.Should().Be(1);
        cycle.InjectionStartTime.Should().Be(inj);
    }

    [Fact]
    public async SystemTask LastCycle_closes_matching_open_row_and_runs_handlers()
    {
        var immId = Guid.NewGuid();
        using var db = CreateDb();
        db.Imms.Add(new Imm { Id = immId, Name = "IMM", IsActive = true });
        await db.SaveChangesAsync();

        var tracker = new Control.Infrastructure.Services.CycleTracker();
        var spy = new SpyHandler();
        var sut = new CycleProcessingHandler(db, tracker, [spy], NullLogger<CycleProcessingHandler>.Instance, Downtime);

        var start = new DateTime(2026, 8, 9, 12, 0, 0, DateTimeKind.Utc);
        var inj = start.AddMilliseconds(800);
        var end = start.AddSeconds(12);

        await sut.ProcessAsync(MakeContext(immId, "auto",
            currentCycle: new CycleSnapshot(1, start, inj, Cushion: 5.2m)));
        await sut.ProcessAsync(MakeContext(immId, "auto",
            lastCycle: new CompletedCycleSnapshot(1, start, end, inj, Cushion: 5.1m)));

        var cycle = await db.ImmCycles.SingleAsync();
        cycle.EndTime.Should().Be(end);
        cycle.DurationSeconds.Should().Be(12);
        cycle.InjectionDurationMs.Should().Be((int)(end - inj).TotalMilliseconds);
        cycle.Cushion.Should().Be(5.1m);
        cycle.IsSuccessful.Should().BeTrue();
        spy.Called.Should().BeTrue();
    }

    [Fact]
    public async SystemTask Handler_failure_does_not_prevent_other_handlers_from_running()
    {
        var immId = Guid.NewGuid();
        using var db = CreateDb();
        db.Imms.Add(new Imm { Id = immId, Name = "IMM", IsActive = true });
        await db.SaveChangesAsync();

        var tracker = new Control.Infrastructure.Services.CycleTracker();
        var throwing = new ThrowingHandler();
        var spy = new SpyHandler();
        var sut = new CycleProcessingHandler(db, tracker, [throwing, spy], NullLogger<CycleProcessingHandler>.Instance, Downtime);

        var start = DateTime.UtcNow;
        await sut.ProcessAsync(MakeContext(immId, "auto",
            lastCycle: new CompletedCycleSnapshot(1, start, start.AddSeconds(10), null, null)));

        throwing.Called.Should().BeTrue();
        spy.Called.Should().BeTrue("сбой одного хендлера не прерывает конвейер");
    }

    [Fact]
    public async SystemTask LastCycle_without_open_row_creates_and_closes_in_one_step()
    {
        var immId = Guid.NewGuid();
        using var db = CreateDb();
        db.Imms.Add(new Imm { Id = immId, Name = "IMM", IsActive = true });
        await db.SaveChangesAsync();

        var tracker = new Control.Infrastructure.Services.CycleTracker();
        var sut = new CycleProcessingHandler(db, tracker, [], NullLogger<CycleProcessingHandler>.Instance, Downtime);

        var start = new DateTime(2026, 8, 9, 12, 0, 0, DateTimeKind.Utc);
        var end = start.AddSeconds(10);
        // Control не видела currentCycle этого цикла (пропущенное сообщение/рестарт Control)
        await sut.ProcessAsync(MakeContext(immId, "auto",
            lastCycle: new CompletedCycleSnapshot(7, start, end, null, null)));

        var cycle = await db.ImmCycles.SingleAsync();
        cycle.StartTime.Should().Be(start);
        cycle.EndTime.Should().Be(end);
        cycle.DurationSeconds.Should().Be(10);
    }

    [Fact]
    public async SystemTask Repeated_lastCycle_with_same_number_and_start_time_is_not_reprocessed()
    {
        var immId = Guid.NewGuid();
        using var db = CreateDb();
        db.Imms.Add(new Imm { Id = immId, Name = "IMM", IsActive = true });
        await db.SaveChangesAsync();

        var tracker = new Control.Infrastructure.Services.CycleTracker();
        var spy = new SpyHandler();
        var sut = new CycleProcessingHandler(db, tracker, [spy], NullLogger<CycleProcessingHandler>.Instance, Downtime);

        var start = new DateTime(2026, 8, 9, 12, 0, 0, DateTimeKind.Utc);
        var end = start.AddSeconds(10);
        var last = new CompletedCycleSnapshot(1, start, end, null, null);

        await sut.ProcessAsync(MakeContext(immId, "auto", lastCycle: last));
        await sut.ProcessAsync(MakeContext(immId, "auto", lastCycle: last)); // повтор — блок публикуется в каждом сообщении

        (await db.ImmCycles.CountAsync()).Should().Be(1, "дедупликация по (Number, StartTime)");
    }

    [Fact]
    public async SystemTask Reused_cycle_number_with_different_start_time_creates_two_distinct_rows()
    {
        var immId = Guid.NewGuid();
        using var db = CreateDb();
        db.Imms.Add(new Imm { Id = immId, Name = "IMM", IsActive = true });
        await db.SaveChangesAsync();

        var tracker = new Control.Infrastructure.Services.CycleTracker();
        var sut = new CycleProcessingHandler(db, tracker, [], NullLogger<CycleProcessingHandler>.Instance, Downtime);

        var start1 = new DateTime(2026, 8, 9, 8, 0, 0, DateTimeKind.Utc);
        var start2 = new DateTime(2026, 8, 9, 14, 0, 0, DateTimeKind.Utc); // серия сбросилась, тот же Number=1

        await sut.ProcessAsync(MakeContext(immId, "auto",
            lastCycle: new CompletedCycleSnapshot(1, start1, start1.AddSeconds(10), null, null)));
        await sut.ProcessAsync(MakeContext(immId, "auto",
            lastCycle: new CompletedCycleSnapshot(1, start2, start2.AddSeconds(10), null, null)));

        (await db.ImmCycles.CountAsync()).Should().Be(2, "разные StartTime — разные физические циклы, несмотря на одинаковый Number");
    }

    [Fact]
    public async SystemTask Tracker_rebuilt_after_control_restart_finds_existing_open_row_via_db_check()
    {
        var immId = Guid.NewGuid();
        using var db = CreateDb();
        db.Imms.Add(new Imm { Id = immId, Name = "IMM", IsActive = true });
        await db.SaveChangesAsync();

        var start = new DateTime(2026, 8, 9, 12, 0, 0, DateTimeKind.Utc);
        var current = new CycleSnapshot(1, start, null, null);

        var trackerBeforeRestart = new Control.Infrastructure.Services.CycleTracker();
        var sutBeforeRestart = new CycleProcessingHandler(db, trackerBeforeRestart, [], NullLogger<CycleProcessingHandler>.Instance, Downtime);
        await sutBeforeRestart.ProcessAsync(MakeContext(immId, "auto", currentCycle: current));

        // "Рестарт Control" — новый трекер без памяти, тот же коннектор повторяет currentCycle
        var trackerAfterRestart = new Control.Infrastructure.Services.CycleTracker();
        var sutAfterRestart = new CycleProcessingHandler(db, trackerAfterRestart, [], NullLogger<CycleProcessingHandler>.Instance, Downtime);
        await sutAfterRestart.ProcessAsync(MakeContext(immId, "auto", currentCycle: current));

        (await db.ImmCycles.CountAsync()).Should().Be(1, "ЗА-проверка в БД предотвращает дубль после рестарта Control");
    }

    /// ТПА с заданием (гнёзд 2) в заданном статусе.
    private static async System.Threading.Tasks.Task<EntityTask> SeedTaskAsync(
        ControlDbContext db, Guid immId, EntityTaskStatus status)
    {
        var mold = new Mold { Name = "M", FormId = Guid.NewGuid().ToString(), Cavities = 4 };
        var product = new Core.Entities.Product
        {
            ProductTypeId = Guid.NewGuid(), Article = "0", Name = "P", FullArticle = "T.0"
        };
        var imm = new Imm { Id = immId, Name = "IMM", IsActive = true };
        var task = new EntityTask
        {
            ImmId = immId, MoldId = mold.Id, Mold = mold, ProductId = product.Id, Product = product,
            Imm = imm, PlanQuantity = 100, Cavities = 2, Status = status,
            SetupStartedAt = T0.AddMinutes(-5)
        };
        db.AddRange(mold, product, imm, task);
        await db.SaveChangesAsync();
        return task;
    }

    [Fact]
    public async SystemTask Setup_task_writes_cycle_with_zero_setup_good()
    {
        var immId = Guid.NewGuid();
        using var db = CreateDb();
        var task = await SeedTaskAsync(db, immId, EntityTaskStatus.Setup);

        await MakeSut(db).ProcessAsync(MakeContext(immId, "manual",
            currentCycle: new CycleSnapshot(1, T0, null, null)));

        var cycle = await db.ImmCycles.SingleAsync();
        cycle.TaskId.Should().Be(task.Id);
        cycle.MoldId.Should().Be(task.MoldId);
        cycle.Cavities.Should().Be(2);
        cycle.SetupGoodQuantity.Should().Be(0);
    }

    [Fact]
    public async SystemTask Setup_task_creates_row_on_unseen_lastCycle()
    {
        var immId = Guid.NewGuid();
        using var db = CreateDb();
        var task = await SeedTaskAsync(db, immId, EntityTaskStatus.Setup);

        await MakeSut(db).ProcessAsync(MakeContext(immId, "manual",
            lastCycle: new CompletedCycleSnapshot(1, T0, T0.AddSeconds(10), null, null)));

        var cycle = await db.ImmCycles.SingleAsync();
        cycle.TaskId.Should().Be(task.Id);
        cycle.MoldId.Should().Be(task.MoldId);
        cycle.Cavities.Should().Be(2);
        cycle.EndTime.Should().Be(T0.AddSeconds(10));
        cycle.SetupGoodQuantity.Should().Be(0);
    }

    [Fact]
    public async SystemTask Alarm_setup_cycle_is_unsuccessful_with_zero_good()
    {
        var immId = Guid.NewGuid();
        using var db = CreateDb();
        await SeedTaskAsync(db, immId, EntityTaskStatus.Setup);
        var sut = MakeSut(db);

        await sut.ProcessAsync(MakeContext(immId, "manual", currentCycle: new CycleSnapshot(1, T0, null, null)));
        await sut.ProcessAsync(MakeContext(immId, "alarm",
            lastCycle: new CompletedCycleSnapshot(1, T0, T0.AddSeconds(5), null, null)));

        var cycle = await db.ImmCycles.SingleAsync();
        cycle.IsSuccessful.Should().BeFalse();
        cycle.SetupGoodQuantity.Should().Be(0);
    }

    [Fact]
    public async SystemTask InProgress_cycle_after_setup_cycle_has_null_pause()
    {
        var immId = Guid.NewGuid();
        using var db = CreateDb();
        await SeedTaskAsync(db, immId, EntityTaskStatus.InProgress);
        db.ImmCycles.Add(new Core.Entities.ImmCycle
        {
            ImmId = immId, CycleNumber = 1, StartTime = T0, EndTime = T0.AddSeconds(12), SetupGoodQuantity = 0
        });
        await db.SaveChangesAsync();

        await MakeSut(db).ProcessAsync(MakeContext(immId, "auto",
            currentCycle: new CycleSnapshot(2, T0.AddSeconds(17), null, null)));

        var cycle = await db.ImmCycles.SingleAsync(c => c.CycleNumber == 2);
        cycle.SetupGoodQuantity.Should().BeNull();
        cycle.PauseDurationMs.Should().BeNull();
    }

    [Fact]
    public async SystemTask Stale_tracked_task_is_reloaded_before_cycle_write()
    {
        var immId = Guid.NewGuid();
        var name = Guid.NewGuid().ToString();
        var options = new DbContextOptionsBuilder<ControlDbContext>().UseInMemoryDatabase(name).Options;
        using var db = new ControlDbContext(options);
        var task = await SeedTaskAsync(db, immId, EntityTaskStatus.Setup); // остаётся в трекере как Setup

        using (var other = new ControlDbContext(options))
        {
            (await other.ShiftTasks.SingleAsync(t => t.Id == task.Id)).Status = EntityTaskStatus.InProgress;
            await other.SaveChangesAsync();
        }

        await MakeSut(db).ProcessAsync(MakeContext(immId, "auto",
            currentCycle: new CycleSnapshot(1, T0, null, null)));

        (await db.ImmCycles.SingleAsync()).SetupGoodQuantity.Should().BeNull();
    }

    [Fact]
    public async SystemTask Stale_tracked_open_row_is_reloaded_before_close()
    {
        var immId = Guid.NewGuid();
        var name = Guid.NewGuid().ToString();
        var options = new DbContextOptionsBuilder<ControlDbContext>().UseInMemoryDatabase(name).Options;
        using var db = new ControlDbContext(options);
        await SeedTaskAsync(db, immId, EntityTaskStatus.Setup);
        var spy = new SpyHandler();
        var sut = new CycleProcessingHandler(db, new Control.Infrastructure.Services.CycleTracker(), [spy],
            NullLogger<CycleProcessingHandler>.Instance, Downtime);
        await sut.ProcessAsync(MakeContext(immId, "manual", currentCycle: new CycleSnapshot(1, T0, null, null)));

        using (var other = new ControlDbContext(options))
        {
            (await other.ImmCycles.SingleAsync()).SetupGoodQuantity = null;
            await other.SaveChangesAsync();
        }

        await sut.ProcessAsync(MakeContext(immId, "auto",
            lastCycle: new CompletedCycleSnapshot(1, T0, T0.AddSeconds(10), null, null)));

        (await db.ImmCycles.SingleAsync()).SetupGoodQuantity.Should().BeNull();
    }

    [Fact]
    public async SystemTask Processing_waits_for_imm_cycle_gate()
    {
        var immId = Guid.NewGuid();
        using var db = CreateDb();
        await SeedTaskAsync(db, immId, EntityTaskStatus.InProgress);
        var gate = await Control.Infrastructure.Services.ImmCycleGate.AcquireAsync(immId);

        var processing = MakeSut(db).ProcessAsync(MakeContext(immId, "auto",
            currentCycle: new CycleSnapshot(1, T0, null, null)));
        processing.IsCompleted.Should().BeFalse();

        gate.Dispose();
        await processing;
        (await db.ImmCycles.CountAsync()).Should().Be(1);
    }

    [Fact]
    public async SystemTask InProgress_cycle_snapshots_cavities_and_task_at_open_time()
    {
        var immId = Guid.NewGuid();
        using var db = CreateDb();
        var mold = new Mold { Name = "M", FormId = Guid.NewGuid().ToString(), Cavities = 4 };
        var product = new Core.Entities.Product
        {
            ProductTypeId = Guid.NewGuid(), Article = "0", Name = "P", FullArticle = "T.0"
        };
        var imm = new Imm { Id = immId, Name = "IMM", IsActive = true };
        var task = new EntityTask
        {
            ImmId = immId, MoldId = mold.Id, Mold = mold, ProductId = product.Id, Product = product,
            Imm = imm, PlanQuantity = 100, Cavities = 2, Status = EntityTaskStatus.InProgress
        };
        db.AddRange(mold, product, imm, task);
        await db.SaveChangesAsync();

        var tracker = new Control.Infrastructure.Services.CycleTracker();
        var sut = new CycleProcessingHandler(db, tracker, [], NullLogger<CycleProcessingHandler>.Instance, Downtime);

        await sut.ProcessAsync(MakeContext(immId, "auto",
            currentCycle: new CycleSnapshot(1, DateTime.UtcNow, null, null)));

        var cycle = await db.ImmCycles.SingleAsync();
        cycle.Cavities.Should().Be(2);
        cycle.TaskId.Should().Be(task.Id);
        cycle.MoldId.Should().Be(mold.Id);
    }

    [Fact]
    public async SystemTask InProgress_lastCycle_without_open_row_snapshots_task_cavities()
    {
        var immId = Guid.NewGuid();
        using var db = CreateDb();
        var mold = new Mold { Name = "M", FormId = Guid.NewGuid().ToString(), Cavities = 4 };
        var product = new Core.Entities.Product
        {
            ProductTypeId = Guid.NewGuid(), Article = "0", Name = "P", FullArticle = "T.0"
        };
        var imm = new Imm { Id = immId, Name = "IMM", IsActive = true };
        var task = new EntityTask
        {
            ImmId = immId, MoldId = mold.Id, Mold = mold, ProductId = product.Id, Product = product,
            Imm = imm, PlanQuantity = 100, Cavities = 2, Status = EntityTaskStatus.InProgress
        };
        db.AddRange(mold, product, imm, task);
        await db.SaveChangesAsync();
        var tracker = new Control.Infrastructure.Services.CycleTracker();
        var sut = new CycleProcessingHandler(db, tracker, [], NullLogger<CycleProcessingHandler>.Instance, Downtime);
        var start = DateTime.UtcNow.AddSeconds(-10);

        await sut.ProcessAsync(MakeContext(immId, "auto",
            lastCycle: new CompletedCycleSnapshot(1, start, start.AddSeconds(10), null, null)));

        var cycle = await db.ImmCycles.SingleAsync();
        cycle.Cavities.Should().Be(2);
        cycle.TaskId.Should().Be(task.Id);
    }

    [Fact]
    public async SystemTask Alarm_mode_at_close_marks_cycle_unsuccessful()
    {
        var immId = Guid.NewGuid();
        using var db = CreateDb();
        db.Imms.Add(new Imm { Id = immId, Name = "IMM", IsActive = true });
        await db.SaveChangesAsync();

        var tracker = new Control.Infrastructure.Services.CycleTracker();
        var sut = new CycleProcessingHandler(db, tracker, [], NullLogger<CycleProcessingHandler>.Instance, Downtime);

        var start = DateTime.UtcNow;
        await sut.ProcessAsync(MakeContext(immId, "auto",
            currentCycle: new CycleSnapshot(1, start, null, null)));
        await sut.ProcessAsync(MakeContext(immId, "ALARM",
            lastCycle: new CompletedCycleSnapshot(1, start, start.AddSeconds(5), null, null)));

        var cycle = await db.ImmCycles.SingleAsync();
        cycle.IsSuccessful.Should().BeFalse("режим ALARM в сообщении, закрывающем цикл, → цикл неуспешен");
    }
}
