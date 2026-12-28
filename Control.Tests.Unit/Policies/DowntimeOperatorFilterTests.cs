using Control.Core.Policies;
using FluentAssertions;

namespace Control.Tests.Unit.Policies;

public class DowntimeOperatorFilterTests
{
    private static readonly DateTime Day = new(2026, 12, 21, 0, 0, 0, DateTimeKind.Utc);
    private static DateTime At(double hours) => Day.AddHours(hours);
    private static Guid Id(int n) => new(n, 0, 0, new byte[8]);

    // Смена 08:00–20:00
    private static OperatorAssignmentPeriod P(string id, double assigned, double? unassigned = null) =>
        new(id, id, At(assigned), unassigned is { } u ? At(u) : null, At(8), At(20));

    private static readonly OperatorAssignmentPeriod[] Assignments = [P("a", 8, 12), P("b", 11, 15)];

    private static IEnumerable<(double, double)> Intervals(string[] ids, bool withoutOperator = false) =>
        DowntimeOperatorFilter.Intervals(Assignments, ids.ToHashSet(), withoutOperator, At(0), At(24))
            .Select(x => ((x.Start - Day).TotalHours, (x.End - Day).TotalHours));

    [Fact]
    public void OneOperator_OnlyOwnTime() => Intervals(["b"]).Should().Equal((11, 15));

    [Fact]
    public void TwoOperators_CommonTimeOnce() => Intervals(["a", "b"]).Should().Equal((8, 15));

    [Fact]
    public void WithoutOperator_TimeWhenNobodyAssigned() => Intervals([], true).Should().Equal((0, 8), (15, 24));

    [Fact]
    public void OperatorAndWithoutOperator_Combined() => Intervals(["a"], true).Should().Equal((0, 12), (15, 24));

    [Fact]
    public void Unknown_Nothing() => Intervals(["x"]).Should().BeEmpty();

    [Fact]
    public void Downtime_ReplacedOperator_GetsOnlyHisPart()
    {
        var segments = DowntimeAllocation.Segments([new(Id(1), At(10), At(16), false)], At(0), At(24));

        DowntimeOperatorFilter.CountedSeconds(segments, [(At(8), At(12))], At(0))
            .Should().BeEquivalentTo(new Dictionary<Guid, long> { [Id(1)] = 7200 });
    }

    [Fact]
    public void OverlappedTime_StaysWithWinner()
    {
        // 10–12 без причины, 11–12 перекрыто записью с причиной; литейщик работал 11–12
        var segments = DowntimeAllocation.Segments(
            [new(Id(1), At(10), At(12), false), new(Id(2), At(11), At(12), true)], At(0), At(24));

        DowntimeOperatorFilter.CountedSeconds(segments, [(At(11), At(12))], At(0)).Keys.Should().Equal(Id(2));
    }

    [Fact]
    public void ComplementaryIntervals_SumToWhole()
    {
        var segments = DowntimeAllocation.Segments([new(Id(1), At(1).AddSeconds(0.4), At(20).AddSeconds(0.7), false)], At(0), At(24));
        long Sum(string[] ids, bool none) => DowntimeOperatorFilter.CountedSeconds(segments,
            DowntimeOperatorFilter.Intervals([P("a", 9.0001, 12.0003)], ids.ToHashSet(), none, At(0), At(24)), At(0)).Values.Sum();

        (Sum(["a"], false) + Sum([], true)).Should().Be(
            DowntimeAllocation.CountedSeconds([new(Id(1), At(1).AddSeconds(0.4), At(20).AddSeconds(0.7), false)], At(0), At(24))[Id(1)]);
    }
}
