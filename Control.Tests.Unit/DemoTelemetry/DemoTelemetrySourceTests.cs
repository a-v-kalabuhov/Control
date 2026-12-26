using Control.Core.Entities;
using Control.Core.Enums;
using Control.Infrastructure.Data;
using Control.Infrastructure.DemoTelemetry;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using EntityTaskStatus = Control.Core.Enums.TaskStatus;
using Task = System.Threading.Tasks.Task;

namespace Control.Tests.Unit.DemoTelemetry;

public sealed class DemoTelemetrySourceTests : IDisposable
{
    private static readonly DateTime T0 = new(2026, 12, 26, 9, 0, 0, DateTimeKind.Utc);

    private readonly ServiceProvider _services;
    private readonly DemoTelemetrySource _sut;

    public DemoTelemetrySourceTests()
    {
        var database = Guid.NewGuid().ToString();
        _services = new ServiceCollection()
            .AddDbContext<ControlDbContext>(options => options.UseInMemoryDatabase(database))
            .BuildServiceProvider();
        _sut = new DemoTelemetrySource(_services.GetRequiredService<IServiceScopeFactory>());
    }

    public void Dispose() => _services.Dispose();

    private async Task Seed(params object[] entities)
    {
        using var scope = _services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ControlDbContext>();
        db.AddRange(entities);
        await db.SaveChangesAsync();
    }

    private static Imm Machine(bool active = true) => new() { Name = "IMM", IsActive = active };

    private static ShiftTask Job(Imm imm, EntityTaskStatus status) => new()
    {
        ImmId = imm.Id, MoldId = Guid.NewGuid(), ProductId = Guid.NewGuid(), Status = status,
        WorkMode = WorkMode.SemiAuto, PlanQuantity = 500, ActualQuantity = 40, Cavities = 4,
        PlannedFullCycleSeconds = 30, PlannedInjectionCycleSeconds = 5
    };

    [Fact]
    public async Task Reads_active_imms_with_current_task_and_manual_downtime()
    {
        var working = Machine();
        var setup = Machine();
        var waiting = Machine();
        var archived = Machine(active: false);
        var job = Job(working, EntityTaskStatus.InProgress);
        await Seed(working, setup, waiting, archived, job,
            Job(setup, EntityTaskStatus.Setup), Job(archived, EntityTaskStatus.InProgress),
            Job(waiting, EntityTaskStatus.Planned), Job(waiting, EntityTaskStatus.Issued),
            Job(waiting, EntityTaskStatus.Completed));

        var snapshots = await _sut.ReadAsync(CancellationToken.None);

        snapshots.Select(s => s.ImmId).Should().BeEquivalentTo(new[] { working.Id, setup.Id, waiting.Id });
        snapshots.Single(s => s.ImmId == working.Id).Task.Should().Be(new DemoTaskSnapshot(
            job.Id, EntityTaskStatus.InProgress, WorkMode.SemiAuto, 500, 40, 4, 30, 5));
        snapshots.Single(s => s.ImmId == setup.Id).Task!.Status.Should().Be(EntityTaskStatus.Setup);
        snapshots.Single(s => s.ImmId == waiting.Id).Task.Should().BeNull();
        snapshots.Should().OnlyContain(s => !s.HasOpenManualDowntime);
    }

    [Fact]
    public async Task Auto_and_closed_downtimes_are_ignored()
    {
        var ignored = Machine();
        var stopped = Machine();
        await Seed(ignored, stopped,
            new Event { ImmId = ignored.Id, EventType = EventType.Downtime, IsAuto = true, StartTime = T0 },
            new Event { ImmId = ignored.Id, EventType = EventType.Downtime, StartTime = T0, EndTime = T0.AddMinutes(5) },
            new Event { ImmId = stopped.Id, EventType = EventType.Downtime, StartTime = T0 });

        var snapshots = await _sut.ReadAsync(CancellationToken.None);

        snapshots.Single(s => s.ImmId == ignored.Id).HasOpenManualDowntime.Should().BeFalse();
        snapshots.Single(s => s.ImmId == stopped.Id).HasOpenManualDowntime.Should().BeTrue();
    }

    [Fact]
    public async Task Last_cycle_is_latest_by_start()
    {
        var imm = Machine();
        var other = Machine();
        var taskId = Guid.NewGuid();
        await Seed(imm, other,
            new ImmCycle { ImmId = imm.Id, CycleNumber = 9, StartTime = T0, EndTime = T0.AddSeconds(20) },
            new ImmCycle { ImmId = imm.Id, CycleNumber = 2, StartTime = T0.AddMinutes(1), TaskId = taskId, Cavities = 4 },
            new ImmCycle { ImmId = other.Id, CycleNumber = 7, StartTime = T0.AddHours(1) });

        var last = await _sut.ReadLastCycleAsync(imm.Id, CancellationToken.None);

        last.Should().Be(new DemoStoredCycle(2, T0.AddMinutes(1), null, taskId, 4));
        (await _sut.ReadLastCycleAsync(Guid.NewGuid(), CancellationToken.None)).Should().BeNull();
    }
}
