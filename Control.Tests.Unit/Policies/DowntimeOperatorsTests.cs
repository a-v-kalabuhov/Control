using Control.Core.Policies;
using FluentAssertions;

namespace Control.Tests.Unit.Policies;

public class DowntimeOperatorsTests
{
    private static readonly DateTime Day = new(2026, 12, 21, 0, 0, 0, DateTimeKind.Utc);
    private static DateTime At(double hours) => Day.AddHours(hours);

    // Смены по 12 часов: дневная 08:00–20:00, следующая 20:00–08:00.
    private static OperatorAssignmentPeriod P(
        string id, string name, double assigned, double? unassigned = null, double shiftStart = 8) =>
        new(id, name, At(assigned), unassigned is { } u ? At(u) : null, At(shiftStart), At(shiftStart + 12));

    private static IReadOnlyList<string> Names(double from, double to, params OperatorAssignmentPeriod[] periods) =>
        DowntimeOperators.Names(periods, At(from), At(to));

    [Fact]
    public void ReplacedMidDowntime_BothInOrder() =>
        Names(9, 11, P("2", "Иванов", 10), P("1", "Петров", 8, 10))
            .Should().Equal("Петров", "Иванов");

    [Fact]
    public void TwoAtOnce_OrderedByName() =>
        Names(9, 11, P("1", "Петров", 8), P("2", "Иванов", 8))
            .Should().Equal("Иванов", "Петров");

    [Fact]
    public void AssignmentOutsideWindow_Ignored() =>
        Names(10, 11, P("1", "Петров", 8, 10)).Should().BeEmpty();

    [Fact]
    public void AssignmentStartingAtWindowEnd_Ignored() =>
        Names(9, 11, P("1", "Петров", 11)).Should().BeEmpty();

    [Fact]
    public void SamePersonInTwoShifts_Once() =>
        Names(19, 21, P("1", "Петров", 8), P("1", "Петров", 20, shiftStart: 20))
            .Should().Equal("Петров");

    [Fact]
    public void Namesakes_BothShown() =>
        Names(9, 11, P("1", "Петров", 8), P("2", "Петров", 8))
            .Should().Equal("Петров", "Петров");

    [Fact]
    public void UnassignedAfterShiftEnd_IsClippedByShift() =>
        Names(20.5, 21, P("1", "Петров", 8)).Should().BeEmpty();

    [Fact]
    public void EmptyInterval_Ignored() =>
        Names(9, 11, P("1", "Петров", 10, 10)).Should().BeEmpty();

    [Fact]
    public void Nobody_Empty() =>
        Names(9, 11).Should().BeEmpty();
}
