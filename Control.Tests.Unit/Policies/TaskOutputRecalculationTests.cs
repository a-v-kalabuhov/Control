using FluentAssertions;
using Control.Core.Policies;
using Xunit;

namespace Control.Tests.Unit.Policies;

public class TaskOutputRecalculationTests
{
    private static readonly DateTime T0 = new(2026, 12, 1, 8, 0, 0, DateTimeKind.Utc);
    private static readonly ClosedShiftWindow[] NoShifts = [];

    private static TaskCycleSnapshot Cycle(DateTime? end, int cavities = 4, bool successful = true) =>
        new(Guid.NewGuid(), end, successful, cavities);

    [Fact]
    public void RecalculatesAllCycles_WhenNoClosedShifts()
    {
        var cycles = new[] { Cycle(T0), Cycle(T0.AddMinutes(1)) };

        var plan = TaskOutputRecalculation.Build(cycles, NoShifts, 3);

        plan.OutputQuantity.Should().Be(6);
        plan.CycleIds.Should().BeEquivalentTo(cycles.Select(c => c.Id));
        plan.HasChanges.Should().BeTrue();
        plan.HasProtectedCycles.Should().BeFalse();
    }

    [Fact]
    public void ClosedShiftWindow_IsHalfOpen()
    {
        var shift = new ClosedShiftWindow(T0, T0.AddHours(8));
        var before = Cycle(T0.AddSeconds(-1));
        var first = Cycle(T0);
        var after = Cycle(T0.AddHours(8));

        var plan = TaskOutputRecalculation.Build([before, first, after], [shift], 3);

        plan.CycleIds.Should().BeEquivalentTo([before.Id, after.Id]);
        plan.OutputQuantity.Should().Be(3 + 4 + 3);
        plan.HasProtectedCycles.Should().BeTrue();
    }

    [Fact]
    public void AllCyclesInClosedShifts_NothingToRecalculate()
    {
        var plan = TaskOutputRecalculation.Build(
            [Cycle(T0.AddHours(1))], [new ClosedShiftWindow(T0, T0.AddHours(8))], 3);

        plan.HasChanges.Should().BeFalse();
        plan.OutputQuantity.Should().Be(4);
    }

    [Fact]
    public void OpenAndFailedCycles_ChangeSnapshotButNotOutput()
    {
        var open = Cycle(null);
        var failed = Cycle(T0, successful: false);

        var plan = TaskOutputRecalculation.Build([open, failed], NoShifts, 3);

        plan.CycleIds.Should().BeEquivalentTo([open.Id, failed.Id]);
        plan.OutputQuantity.Should().Be(0);
        plan.SuccessfulCycles.Should().Be(0);
        plan.HasChanges.Should().BeFalse();
    }

    [Fact]
    public void SameCavities_NoChanges()
    {
        var plan = TaskOutputRecalculation.Build([Cycle(T0, cavities: 3)], NoShifts, 3);

        plan.HasChanges.Should().BeFalse();
        plan.CycleIds.Should().BeEmpty();
        plan.OutputQuantity.Should().Be(3);
    }
}
