using FluentAssertions;
using Control.Core.Policies;
using Xunit;

namespace Control.Tests.Unit.Policies;

public class PlanConflictDetectorTests
{
    private static readonly DateTime T0 = new(2026, 10, 20, 8, 0, 0, DateTimeKind.Utc);
    private static readonly TimeSpan Threshold = TimeSpan.FromMinutes(20);
    private static readonly Guid ImmA = Guid.NewGuid(), ImmB = Guid.NewGuid();
    private static readonly Guid MoldX = Guid.NewGuid(), MoldY = Guid.NewGuid();

    private static OccupancySegment S(OccupancyKind kind, int from, int to) => new(kind, T0.AddMinutes(from), T0.AddMinutes(to));
    private static ConflictTaskInput Task(Guid imm, Guid mold, params OccupancySegment[] segs) => new(Guid.NewGuid(), imm, mold, segs);

    [Fact]
    public void Plan_vs_plan_on_same_imm_over_threshold_is_plan_conflict()
    {
        var a = Task(ImmA, MoldX, S(OccupancyKind.Plan, 0, 100));
        var b = Task(ImmA, MoldY, S(OccupancyKind.Plan, 60, 160));

        var r = PlanConflictDetector.Detect(new[] { b, a }, Threshold);

        r.Should().ContainSingle().Which.Should().Be(new PlanConflict(a.TaskId, b.TaskId, ConflictResource.Imm,
            ConflictKind.Plan, T0.AddMinutes(60), T0.AddMinutes(100), 40 * 60));
    }

    [Fact]
    public void Overlap_just_over_threshold_reports_seconds_above_threshold()
    {
        // 20 мин + 0,5 с: округление вниз показало бы ровно 1200 с, т.е. «не больше порога»
        var a = Task(ImmA, MoldX, S(OccupancyKind.Plan, 0, 100));
        var b = Task(ImmA, MoldY, new OccupancySegment(OccupancyKind.Plan, T0.AddMinutes(80).AddMilliseconds(-500), T0.AddMinutes(160)));

        PlanConflictDetector.Detect(new[] { a, b }, Threshold).Single().OverlapSeconds.Should().Be(20 * 60 + 1);
    }

    [Fact]
    public void Overlap_equal_to_threshold_is_not_a_conflict()
    {
        var a = Task(ImmA, MoldX, S(OccupancyKind.Plan, 0, 100));
        var b = Task(ImmA, MoldY, S(OccupancyKind.Plan, 80, 160));

        PlanConflictDetector.Detect(new[] { a, b }, Threshold).Should().BeEmpty();
    }

    [Fact]
    public void Overlap_one_second_over_threshold_is_a_conflict()
    {
        var a = Task(ImmA, MoldX, new OccupancySegment(OccupancyKind.Plan, T0, T0.AddMinutes(100)));
        var b = Task(ImmA, MoldY, new OccupancySegment(OccupancyKind.Plan, T0.AddMinutes(80).AddSeconds(-1), T0.AddMinutes(160)));

        PlanConflictDetector.Detect(new[] { a, b }, Threshold).Should().ContainSingle();
    }

    [Fact]
    public void Touching_segments_are_not_a_conflict_even_with_zero_threshold()
    {
        var a = Task(ImmA, MoldX, S(OccupancyKind.Plan, 0, 100));
        var b = Task(ImmA, MoldY, S(OccupancyKind.Plan, 100, 160));

        PlanConflictDetector.Detect(new[] { a, b }, TimeSpan.Zero).Should().BeEmpty();
    }

    [Theory]
    [InlineData(OccupancyKind.Fact)]
    [InlineData(OccupancyKind.Forecast)]
    public void Any_fact_or_forecast_in_pair_makes_deviation_conflict(OccupancyKind kind)
    {
        var running = Task(ImmA, MoldX, S(OccupancyKind.Fact, 0, 50), S(OccupancyKind.Forecast, 50, 120));
        var planned = Task(ImmA, MoldY, S(OccupancyKind.Plan, kind == OccupancyKind.Fact ? 10 : 70, 200));

        PlanConflictDetector.Detect(new[] { running, planned }, Threshold)
            .Should().ContainSingle().Which.Kind.Should().Be(ConflictKind.Deviation);
    }

    [Fact]
    public void Overlap_is_summed_over_all_segment_pairs()
    {
        // факт 0..50 и прогноз 50..70 против плана 40..200 → 10 + 20 = 30 мин > 20
        var running = Task(ImmA, MoldX, S(OccupancyKind.Fact, 0, 50), S(OccupancyKind.Forecast, 50, 70));
        var planned = Task(ImmA, MoldY, S(OccupancyKind.Plan, 40, 200));

        var c = PlanConflictDetector.Detect(new[] { running, planned }, Threshold).Single();

        c.OverlapSeconds.Should().Be(30 * 60);
        c.OverlapStart.Should().Be(T0.AddMinutes(40));
        c.OverlapEnd.Should().Be(T0.AddMinutes(70));
    }

    [Fact]
    public void Same_mold_on_different_imms_is_mold_conflict()
    {
        var a = Task(ImmA, MoldX, S(OccupancyKind.Plan, 0, 100));
        var b = Task(ImmB, MoldX, S(OccupancyKind.Plan, 50, 150));

        PlanConflictDetector.Detect(new[] { a, b }, Threshold)
            .Should().ContainSingle().Which.Resource.Should().Be(ConflictResource.Mold);
    }

    [Fact]
    public void Same_imm_and_same_mold_is_one_conflict_on_both_resources()
    {
        var a = Task(ImmA, MoldX, S(OccupancyKind.Plan, 0, 100));
        var b = Task(ImmA, MoldX, S(OccupancyKind.Plan, 50, 150));

        PlanConflictDetector.Detect(new[] { a, b }, Threshold)
            .Should().ContainSingle().Which.Should().Be(new PlanConflict(a.TaskId, b.TaskId, ConflictResource.ImmAndMold,
                ConflictKind.Plan, T0.AddMinutes(50), T0.AddMinutes(100), 50 * 60));
    }

    [Fact]
    public void Queued_task_and_plan_sharing_imm_and_mold_are_one_conflict()
    {
        var queued = Queued(ImmA, MoldX, 10, 200);
        var planned = Task(ImmA, MoldX, S(OccupancyKind.Plan, 100, 400));

        var c = PlanConflictDetector.Detect(new[] { queued, planned }, Threshold).Should().ContainSingle().Subject;

        c.Resource.Should().Be(ConflictResource.ImmAndMold);
        c.Kind.Should().Be(ConflictKind.Deviation);
    }

    [Fact]
    public void Different_imm_and_mold_never_conflict()
    {
        var a = Task(ImmA, MoldX, S(OccupancyKind.Plan, 0, 100));
        var b = Task(ImmB, MoldY, S(OccupancyKind.Plan, 0, 100));

        PlanConflictDetector.Detect(new[] { a, b }, Threshold).Should().BeEmpty();
    }

    [Fact]
    public void Task_without_segments_is_ignored()
    {
        var a = Task(ImmA, MoldX, S(OccupancyKind.Plan, 0, 100));
        var finished = Task(ImmA, MoldX);

        PlanConflictDetector.Detect(new[] { a, finished }, Threshold).Should().BeEmpty();
    }

    // BL-69: очередь просроченных заданий против планов
    private static ConflictTaskInput Queued(Guid imm, Guid mold, int from, int to) =>
        new(Guid.NewGuid(), imm, mold, new[] { S(OccupancyKind.Forecast, from, to) }, Queued: true);

    [Fact]
    public void Long_plan_displaced_by_queue_conflicts_only_with_first_queued_task()
    {
        var queue = Enumerable.Range(0, 5).Select(i => Queued(ImmA, Guid.NewGuid(), 10 + i * 90, 100 + i * 90)).ToList();
        var planned = Task(ImmA, MoldX, S(OccupancyKind.Plan, 0, 1000));

        var c = PlanConflictDetector.Detect(queue.Append(planned).Reverse().ToList(), Threshold)
            .Should().ContainSingle().Subject;

        new[] { c.TaskId, c.OtherTaskId }.Should().BeEquivalentTo(new[] { planned.TaskId, queue[0].TaskId });
        c.Kind.Should().Be(ConflictKind.Deviation);
    }

    [Fact]
    public void Queued_task_overlapping_within_threshold_gives_way_to_next_one()
    {
        var first = Queued(ImmA, MoldX, 10, 100);
        var second = Queued(ImmA, MoldY, 100, 190);
        var planned = Task(ImmA, Guid.NewGuid(), S(OccupancyKind.Plan, 90, 300));

        var c = PlanConflictDetector.Detect(new[] { first, second, planned }, Threshold).Should().ContainSingle().Subject;

        new[] { c.TaskId, c.OtherTaskId }.Should().Contain(second.TaskId);
    }

    [Fact]
    public void Every_displaced_plan_has_its_own_conflict()
    {
        var queued = Queued(ImmA, MoldX, 10, 500);
        var p1 = Task(ImmA, Guid.NewGuid(), S(OccupancyKind.Plan, 50, 150));
        var p2 = Task(ImmA, Guid.NewGuid(), S(OccupancyKind.Plan, 150, 250));

        PlanConflictDetector.Detect(new[] { queued, p1, p2 }, Threshold).Should().HaveCount(2);
    }

    [Fact]
    public void Running_task_conflict_is_kept_next_to_queue_conflict()
    {
        var running = Task(ImmA, MoldX, S(OccupancyKind.Fact, -60, 0), S(OccupancyKind.Forecast, 0, 60));
        var q1 = Queued(ImmA, MoldY, 60, 150);
        var q2 = Queued(ImmA, MoldY, 150, 240);
        var planned = Task(ImmA, Guid.NewGuid(), S(OccupancyKind.Plan, 0, 400));

        PlanConflictDetector.Detect(new[] { running, q1, q2, planned }, Threshold)
            .Select(c => c.TaskId == planned.TaskId ? c.OtherTaskId : c.TaskId)
            .Should().BeEquivalentTo(new[] { running.TaskId, q1.TaskId });
    }

    [Fact]
    public void Queue_conflicts_are_limited_per_resource()
    {
        // Один и тот же план вытеснен на своём ТПА и по своей ПФ, занятой очередью другого ТПА
        var onImm = Queued(ImmA, MoldY, 10, 100);
        var onMold = Queued(ImmB, MoldX, 50, 200);
        var planned = Task(ImmA, MoldX, S(OccupancyKind.Plan, 0, 400));

        PlanConflictDetector.Detect(new[] { onImm, onMold, planned }, Threshold)
            .Select(c => c.Resource).Should().BeEquivalentTo(new[] { ConflictResource.Imm, ConflictResource.Mold });
    }

    [Fact]
    public void Plan_conflicts_come_before_deviation_conflicts()
    {
        var running = Task(ImmA, MoldX, S(OccupancyKind.Fact, 0, 50));
        var p1 = Task(ImmA, MoldY, S(OccupancyKind.Plan, 10, 200));
        var p2 = Task(ImmB, Guid.NewGuid(), S(OccupancyKind.Plan, 300, 400));
        var p3 = Task(ImmB, Guid.NewGuid(), S(OccupancyKind.Plan, 350, 450));

        PlanConflictDetector.Detect(new[] { running, p1, p2, p3 }, Threshold)
            .Select(c => c.Kind).Should().Equal(ConflictKind.Plan, ConflictKind.Deviation);
    }
}
