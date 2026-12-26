using Control.Core.Constants;
using Control.Core.Enums;
using Control.Infrastructure.DemoTelemetry;
using FluentAssertions;
using EntityTaskStatus = Control.Core.Enums.TaskStatus;

namespace Control.Tests.Unit.DemoTelemetry;

public class DemoMachineTests
{
    private static readonly DateTime T0 = new(2026, 12, 26, 9, 0, 0, DateTimeKind.Utc);
    private static readonly Guid ImmId = Guid.Parse("11111111-2222-3333-4444-555555555555");
    private static readonly TimeSpan Tick = TimeSpan.FromMilliseconds(200);

    private readonly Random _random = new(1);

    private static DateTime At(double seconds) => T0.AddSeconds(seconds);

    private static DemoTaskSnapshot Job(EntityTaskStatus status = EntityTaskStatus.InProgress, int plan = 10,
        int actual = 0, int? full = 20, WorkMode workMode = WorkMode.Auto)
        => new(Guid.NewGuid(), status, workMode, plan, actual, 4, full, null);

    private static DemoImmSnapshot Snapshot(DemoTaskSnapshot? task, bool downtime = false) => new(ImmId, task, downtime);

    private DemoMachineState Fresh(DemoImmSnapshot snapshot) => DemoMachine.Restore(null, snapshot, _random);

    private (DemoMachineState State, List<DemoTelemetryMessage> Messages) Run(DemoMachineState state,
        Func<DateTime, DemoImmSnapshot> snapshot, DateTime from, DateTime to,
        Action<DateTime, DemoTelemetryMessage>? onMessage = null)
    {
        var messages = new List<DemoTelemetryMessage>();
        for (var now = from; now < to; now += Tick)
        {
            (state, var message) = DemoMachine.Step(state, snapshot(now), now, _random);
            if (message is null) continue;
            messages.Add(message);
            onMessage?.Invoke(now, message);
        }

        return (state, messages);
    }

    /// <summary>Учёт выпуска: прибавляет гнёзда к факту через заданную задержку после каждого нового lastCycle.</summary>
    private sealed class Shop(DemoTaskSnapshot task, TimeSpan delay)
    {
        private readonly Queue<DateTime> _pending = new();
        private int _lastNumber;

        public DemoTaskSnapshot Task { get; set; } = task;

        public DemoImmSnapshot Snapshot(DateTime now)
        {
            while (_pending.TryPeek(out var due) && due <= now)
            {
                _pending.Dequeue();
                Task = Task with { ActualQuantity = Task.ActualQuantity + Task.Cavities };
            }

            return DemoMachineTests.Snapshot(Task);
        }

        public void Observe(DateTime now, DemoTelemetryMessage message)
        {
            if (message.LastCycle is not { } last || last.Number == _lastNumber) return;
            _lastNumber = last.Number;
            _pending.Enqueue(now + delay);
        }
    }

    private static List<int> ClosedNumbers(IEnumerable<DemoTelemetryMessage> messages)
        => messages.Where(m => m.LastCycle is not null).Select(m => m.LastCycle!.Number).Distinct().ToList();

    [Theory]
    [InlineData(EntityTaskStatus.Setup, false, 0, ImmMode.Manual)]
    [InlineData(EntityTaskStatus.Setup, true, 0, ImmMode.Manual)]
    [InlineData(null, false, 0, ImmMode.Idle)]
    [InlineData(EntityTaskStatus.InProgress, true, 0, ImmMode.Idle)]
    [InlineData(EntityTaskStatus.InProgress, false, 10, ImmMode.Idle)]
    [InlineData(EntityTaskStatus.InProgress, false, 9, ImmMode.Auto)]
    public void Mode_table(EntityTaskStatus? status, bool downtime, int actual, string expected)
    {
        var task = status is { } s ? Job(s, actual: actual) : null;

        DemoMachine.ResolveMode(Snapshot(task, downtime), null, T0).Should().Be(expected);
    }

    [Fact]
    public void Stops_exactly_when_plan_reached()
    {
        var shop = new Shop(Job(), TimeSpan.FromSeconds(3));

        var (_, messages) = Run(Fresh(shop.Snapshot(T0)), shop.Snapshot, T0, At(300), shop.Observe);

        ClosedNumbers(messages).Should().Equal(1, 2, 3);
        shop.Task.ActualQuantity.Should().Be(12);
        var closing = messages.FindIndex(m => m.LastCycle?.Number == 3);
        messages[closing].Mode.Should().Be(ImmMode.Auto);
        messages[closing].CurrentCycle.Should().BeNull();
        messages[closing].Phase.Should().Be(DemoPhase.Opened);
        messages[closing + 1].Mode.Should().Be(ImmMode.Idle);
        messages[closing + 1].LastCycle.Should().Be(messages[closing].LastCycle);
        messages.Skip(closing).Should().OnlyContain(m => m.CurrentCycle == null);
    }

    [Fact]
    public void Current_cycle_carries_injection_start_only_after_it_happened()
    {
        var snapshot = Snapshot(Job(plan: 1000));

        var (_, messages) = Run(Fresh(snapshot), _ => snapshot, T0, At(19));

        messages.Should().OnlyContain(m => m.CurrentCycle != null && m.CurrentCycle.Cushion == null
            && m.CycleCounter == 1 && m.ImmId == ImmId);
        messages.Should().OnlyContain(m => (m.CurrentCycle!.InjectionStartTime == null) == (m.Phase == DemoPhase.Closing));
        messages.Select(m => m.Phase).Should().Contain(DemoPhase.InjectionStart);
    }

    [Fact]
    public void Resumes_after_quantity_added()
    {
        var shop = new Shop(Job(), TimeSpan.FromSeconds(3));
        var (state, before) = Run(Fresh(shop.Snapshot(T0)), shop.Snapshot, T0, At(120), shop.Observe);
        var lastEnd = before[^1].LastCycle!.EndTime;

        shop.Task = shop.Task with { PlanQuantity = 20 };
        var (_, after) = Run(state, shop.Snapshot, At(120), At(122), shop.Observe);

        after[0].Mode.Should().Be(ImmMode.Auto);
        after[0].CurrentCycle!.Number.Should().Be(4);
        after[0].CurrentCycle!.StartTime.Should().BeAfter(lastEnd);
    }

    [Fact]
    public void Quantity_added_before_plan_reached_does_not_interrupt()
    {
        var shop = new Shop(Job(), TimeSpan.FromSeconds(3));
        var (state, first) = Run(Fresh(shop.Snapshot(T0)), shop.Snapshot, T0, At(30), shop.Observe);

        shop.Task = shop.Task with { PlanQuantity = 20 };
        var (_, second) = Run(state, shop.Snapshot, At(30), At(90), shop.Observe);

        var all = first.Concat(second).ToList();
        ClosedNumbers(all).Should().Equal(1, 2, 3, 4);
        all.Should().OnlyContain(m => m.Mode == ImmMode.Auto);
    }

    [Fact]
    public void Uncounted_cycle_does_not_stop_machine()
    {
        var snapshot = Snapshot(Job(plan: 4));

        var (_, messages) = Run(Fresh(snapshot), _ => snapshot, T0, At(45));

        var closing = messages.First(m => m.LastCycle is not null);
        var next = messages.First(m => m.CurrentCycle?.Number == 2);
        (next.TimestampUtc - closing.TimestampUtc).Should()
            .BeGreaterThanOrEqualTo(TimeSpan.FromSeconds(10)).And.BeLessThanOrEqualTo(TimeSpan.FromSeconds(11));
    }

    [Theory]
    [InlineData(WorkMode.Auto, 1.0)]
    [InlineData(WorkMode.SemiAuto, 6.0)]
    public void Pause_depends_on_work_mode(WorkMode workMode, double pause)
    {
        var snapshot = Snapshot(Job(plan: 1000, workMode: workMode));

        var (_, messages) = Run(Fresh(snapshot), _ => snapshot, T0, At(120));

        var closed = messages.Where(m => m.LastCycle is not null).Select(m => m.LastCycle!).DistinctBy(c => c.Number).ToList();
        closed.Should().HaveCountGreaterThan(3);
        closed.Zip(closed.Skip(1), (previous, next) => (next.StartTime - previous.EndTime).TotalSeconds)
            .Should().OnlyContain(gap => gap >= pause && gap <= pause + 0.5);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Interrupted_cycle_is_not_closed(bool manualDowntime)
    {
        var working = Snapshot(Job(plan: 1000));
        var interrupted = manualDowntime ? working with { HasOpenManualDowntime = true } : working with { Task = null };
        var (state, before) = Run(Fresh(working), _ => working, T0, At(28));
        var lastCycle = before[^1].LastCycle;
        lastCycle!.Number.Should().Be(1);
        before[^1].CurrentCycle!.Number.Should().Be(2);

        (state, var stopped) = Run(state, _ => interrupted, At(28), At(80));

        stopped[0].TimestampUtc.Should().BeOnOrBefore(At(29));
        stopped.Should().OnlyContain(m => m.Mode == ImmMode.Idle && m.CurrentCycle == null && m.LastCycle == lastCycle);

        var (_, resumed) = Run(state, _ => working, At(80), At(82));

        resumed[0].Mode.Should().Be(ImmMode.Auto);
        resumed[0].CurrentCycle!.Number.Should().Be(3);
        resumed[0].LastCycle.Should().Be(lastCycle);
    }

    [Fact]
    public void Setup_publishes_manual_without_cycles()
    {
        var task = Job(EntityTaskStatus.Setup);
        var setup = Snapshot(task);

        var (state, messages) = Run(Fresh(setup), _ => setup, T0, At(60));

        messages.Should().NotBeEmpty().And.OnlyContain(m =>
            m.Mode == ImmMode.Manual && m.Phase == DemoPhase.Opened && m.CurrentCycle == null);

        var working = Snapshot(task with { Status = EntityTaskStatus.InProgress });
        var (_, after) = Run(state, _ => working, At(60), At(62));

        after[0].CurrentCycle.Should().NotBeNull();
        after[0].TimestampUtc.Should().BeOnOrBefore(At(61));
    }

    [Fact]
    public void Task_switch_drops_old_cycle()
    {
        var old = Snapshot(Job(plan: 1000));
        var next = Snapshot(Job(plan: 1000));
        var (state, _) = Run(Fresh(old), _ => old, T0, At(8));

        var (_, messages) = Run(state, _ => next, At(8), At(60));

        messages[0].CurrentCycle!.Number.Should().Be(2);
        ClosedNumbers(messages).Should().NotBeEmpty().And.NotContain(1);
    }

    private static DemoStoredCycle Stored(DemoTaskSnapshot task, DateTime start, DateTime? end = null, int? number = 5)
        => new(number, start, end, task.Id, 2);

    [Fact]
    public void Restored_overdue_cycle_closes_once_with_nominal_end()
    {
        var task = Job(plan: 1000);
        var snapshot = Snapshot(task);
        var state = DemoMachine.Restore(Stored(task, At(-60)), snapshot, _random);
        state.Cycle!.Cavities.Should().Be(2);

        var (_, messages) = Run(state, _ => snapshot, T0, At(5));

        messages[0].Mode.Should().Be(ImmMode.Auto);
        messages[0].CurrentCycle.Should().BeNull();
        messages[0].LastCycle!.Number.Should().Be(5);
        messages[0].LastCycle!.StartTime.Should().Be(At(-60));
        messages[0].LastCycle!.EndTime.Should().Be(At(-40));
        messages[1].CurrentCycle!.Number.Should().Be(6);
        ClosedNumbers(messages).Should().Equal(5);
    }

    [Fact]
    public void Restored_running_cycle_is_played_out()
    {
        var task = Job(plan: 1000);
        var snapshot = Snapshot(task);

        var (_, messages) = Run(DemoMachine.Restore(Stored(task, At(-5)), snapshot, _random), _ => snapshot, T0, At(17));

        messages[0].CurrentCycle!.Number.Should().Be(5);
        messages[0].CurrentCycle!.StartTime.Should().Be(At(-5));
        var closing = messages.First(m => m.LastCycle is not null);
        closing.LastCycle!.Number.Should().Be(5);
        closing.LastCycle.EndTime.Should().Be(At(15));
        closing.TimestampUtc.Should().BeOnOrAfter(At(15)).And.BeOnOrBefore(At(15.6));
    }

    [Theory]
    [InlineData("foreignTask")]
    [InlineData("noNumber")]
    [InlineData("microseconds")]
    [InlineData("notAuto")]
    public void Restore_ignores_foreign_cycles(string reason)
    {
        var task = Job();
        var stored = Stored(task, At(-5));
        stored = reason switch
        {
            "foreignTask" => stored with { TaskId = Guid.NewGuid() },
            "noNumber" => stored with { Number = null },
            "microseconds" => stored with { StartUtc = stored.StartUtc.AddTicks(1230) },
            _ => stored
        };

        var state = DemoMachine.Restore(stored, Snapshot(task, downtime: reason == "notAuto"), _random);

        state.Cycle.Should().BeNull();
        state.LastCycle.Should().BeNull();
        state.LastNumber.Should().Be(reason == "noNumber" ? 0 : 5);
        state.NextStartUtc.Should().Be(stored.StartUtc.AddMilliseconds(1));
    }

    [Fact]
    public void Closed_stored_cycle_is_never_republished()
    {
        var task = Job(plan: 1000);
        var snapshot = Snapshot(task);
        var end = At(2).AddTicks(1230);

        var (_, messages) = Run(DemoMachine.Restore(Stored(task, At(-18), end), snapshot, _random),
            _ => snapshot, T0, At(30));

        var first = messages.First(m => m.CurrentCycle is not null);
        first.CurrentCycle!.Number.Should().Be(6);
        first.CurrentCycle.StartTime.Should().BeAfter(end);
        messages[0].LastCycle.Should().BeNull();
        ClosedNumbers(messages).Should().Equal(6);
    }

    [Fact]
    public void Messages_respect_gap_and_heartbeat()
    {
        var shop = new Shop(Job(), TimeSpan.FromSeconds(3));

        var (_, messages) = Run(Fresh(shop.Snapshot(T0)), shop.Snapshot, T0, At(180), shop.Observe);

        messages[0].TimestampUtc.Should().Be(T0);
        messages.Zip(messages.Skip(1), (a, b) => (b.TimestampUtc - a.TimestampUtc).TotalSeconds)
            .Should().OnlyContain(gap => gap >= 0.5 && gap <= 10.2);
    }

    [Fact]
    public void Short_cycle_skips_middle_phases_only()
    {
        var snapshot = Snapshot(Job(plan: 1000, full: 2));

        var (_, messages) = Run(Fresh(snapshot), _ => snapshot, T0, At(30));

        var closed = ClosedNumbers(messages);
        closed.Should().HaveCountGreaterThan(5);
        messages.Where(m => m.CurrentCycle is not null).Select(m => m.CurrentCycle!.Number).Distinct()
            .Should().Contain(closed);
        closed.Should().Equal(Enumerable.Range(1, closed.Count));
    }

    [Fact]
    public void Needs_fresh_snapshot_only_at_cycle_boundaries()
    {
        var snapshot = Snapshot(Job(plan: 1000));
        var (state, _) = Run(Fresh(snapshot), _ => snapshot, T0, At(10));
        DemoMachine.NeedsFreshSnapshot(state, At(10)).Should().BeFalse();
        DemoMachine.NeedsFreshSnapshot(state, At(21)).Should().BeTrue();

        // Цикл пора закрывать, но с прошлого сообщения не прошло 500 мс: шаг его всё равно не закроет.
        var justPublished = state with { PublishedAtUtc = At(21) };
        DemoMachine.NeedsFreshSnapshot(justPublished, At(21.4)).Should().BeFalse();
        DemoMachine.NeedsFreshSnapshot(justPublished, At(21.5)).Should().BeTrue();

        var (closed, _) = DemoMachine.Step(state, snapshot, At(21), _random);
        DemoMachine.NeedsFreshSnapshot(closed, At(21.2)).Should().BeFalse();
        DemoMachine.NeedsFreshSnapshot(closed, At(23)).Should().BeTrue();

        var (idle, _) = DemoMachine.Step(closed, Snapshot(null), At(23), _random);
        DemoMachine.NeedsFreshSnapshot(idle, At(40)).Should().BeFalse();
    }
}
