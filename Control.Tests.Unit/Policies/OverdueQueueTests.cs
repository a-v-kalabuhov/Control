using FluentAssertions;
using Control.Core.Policies;
using Xunit;

namespace Control.Tests.Unit.Policies;

/// <summary>BL-69: просроченные выданные задания прогнозируются очередью, а не с одного и того же «сейчас».</summary>
public class OverdueQueueTests
{
    private static readonly DateTime Now = new(2026, 12, 26, 10, 0, 0, DateTimeKind.Utc);
    private static readonly Guid ImmA = Guid.NewGuid(), ImmB = Guid.NewGuid();
    private static readonly Guid MoldX = Guid.NewGuid(), MoldY = Guid.NewGuid();

    // Наладка 30 мин, выпуск 60 мин, буфер 10 мин: в прогнозе — 90 мин, без буфера
    private static readonly TaskPlan Plan = new(1800, 3600, 600, null);

    private static DateTime At(int minutes) => Now.AddMinutes(minutes);
    private static OccupancySegment Forecast(int from, int to) => new(OccupancyKind.Forecast, At(from), At(to));
    private static QueuedTask Task(Guid imm, Guid mold, int plannedStart, TaskPlan? plan = null, Guid? id = null) =>
        new(id ?? Guid.NewGuid(), imm, mold, At(plannedStart), plan ?? Plan);

    [Fact]
    public void Single_task_starts_after_expected_delay_without_buffer()
    {
        var a = Task(ImmA, MoldX, -60);

        OverdueQueue.Build(new[] { a }, [], Now)[a.TaskId].Should().Be(Forecast(10, 100));
    }

    [Fact]
    public void Tasks_on_same_imm_follow_each_other_in_planned_start_order()
    {
        var third = Task(ImmA, Guid.NewGuid(), -100);
        var first = Task(ImmA, Guid.NewGuid(), -300);
        var second = Task(ImmA, Guid.NewGuid(), -200);

        var r = OverdueQueue.Build(new[] { third, first, second }, [], Now);

        r[first.TaskId].Should().Be(Forecast(10, 100));
        r[second.TaskId].Should().Be(Forecast(100, 190));
        r[third.TaskId].Should().Be(Forecast(190, 280));
    }

    [Fact]
    public void Equal_planned_start_is_ordered_by_id()
    {
        var low = Task(ImmA, MoldX, -60, id: new Guid("00000000-0000-0000-0000-000000000001"));
        var high = Task(ImmA, MoldY, -60, id: new Guid("00000000-0000-0000-0000-000000000002"));

        var r = OverdueQueue.Build(new[] { high, low }, [], Now);

        r[low.TaskId].Start.Should().Be(At(10));
        r[high.TaskId].Start.Should().Be(At(100));
    }

    [Fact]
    public void Different_imm_and_mold_do_not_wait_for_each_other()
    {
        var a = Task(ImmA, MoldX, -60);
        var b = Task(ImmB, MoldY, -30);

        OverdueQueue.Build(new[] { a, b }, [], Now)[b.TaskId].Should().Be(Forecast(10, 100));
    }

    [Fact]
    public void Shared_mold_makes_task_on_other_imm_wait()
    {
        var a = Task(ImmA, MoldX, -60);
        var b = Task(ImmB, MoldX, -30);

        OverdueQueue.Build(new[] { a, b }, [], Now)[b.TaskId].Should().Be(Forecast(100, 190));
    }

    [Fact]
    public void Task_waiting_for_mold_is_not_overtaken_on_its_imm()
    {
        var holdsMold = Task(ImmA, MoldX, -90);
        var waitsMold = Task(ImmB, MoldX, -60);
        var next = Task(ImmB, MoldY, -30);

        var r = OverdueQueue.Build(new[] { holdsMold, waitsMold, next }, [], Now);

        r[waitsMold.TaskId].Should().Be(Forecast(100, 190));
        r[next.TaskId].Should().Be(Forecast(190, 280));
    }

    [Fact]
    public void Queue_waits_for_running_task_on_imm()
    {
        var a = Task(ImmA, MoldX, -60);

        OverdueQueue.Build(new[] { a }, new[] { new RunningOccupancy(ImmA, MoldY, At(45)) }, Now)[a.TaskId]
            .Should().Be(Forecast(45, 135));
    }

    [Fact]
    public void Queue_waits_for_latest_running_task_holding_mold_on_other_imms()
    {
        var a = Task(ImmA, MoldX, -60);
        var running = new[]
        {
            new RunningOccupancy(ImmB, MoldX, At(70)), new RunningOccupancy(Guid.NewGuid(), MoldX, At(40))
        };

        OverdueQueue.Build(new[] { a }, running, Now)[a.TaskId].Should().Be(Forecast(70, 160));
    }

    [Fact]
    public void Running_task_ending_within_delay_does_not_shorten_delay()
    {
        var a = Task(ImmA, MoldX, -60);

        OverdueQueue.Build(new[] { a }, new[] { new RunningOccupancy(ImmA, MoldY, At(3)) }, Now)[a.TaskId]
            .Start.Should().Be(At(10));
    }

    [Fact]
    public void Huge_plan_is_clamped_to_max_date_and_task_behind_it_has_no_forecast()
    {
        var huge = Task(ImmA, MoldX, -60, new TaskPlan(1800, long.MaxValue / 2, 0, null));
        var next = Task(ImmA, MoldY, -30);

        var r = OverdueQueue.Build(new[] { huge, next }, [], Now);

        r[huge.TaskId].Should().Be(new OccupancySegment(OccupancyKind.Forecast, At(10), DateTime.MaxValue));
        r[huge.TaskId].End.Kind.Should().Be(DateTimeKind.Utc);
        r.Should().NotContainKey(next.TaskId);
    }
}
