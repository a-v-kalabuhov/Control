using FluentAssertions;
using Wintime.Control.Core.Entities;
using Wintime.Control.DemoTools.Planning;
using static Wintime.Control.Tests.Unit.DemoTools.DemoTestData;

namespace Wintime.Control.Tests.Unit.DemoTools;

public class CrewCalendarTests
{
    // t0 — UTC; ожидания — (дата, позиция) текущей, pending и ближайшей смены shiftlead
    [Theory]
    [InlineData(9, 0, 10, 1, 9, 2, 10, 2)]    // 12:00 МСК — идёт день, pending — ночь 9-го
    [InlineData(20, 0, 10, 2, 10, 1, 11, 1)]  // 23:00 МСК — идёт ночь, pending — день 10-го
    [InlineData(5, 0, 10, 1, 9, 2, 10, 2)]    // ровно 08:00 МСК — день уже текущий
    [InlineData(4, 59, 9, 2, 9, 1, 10, 1)]    // 07:59 МСК — ещё ночь 9-го
    [InlineData(17, 0, 10, 2, 10, 1, 11, 1)]  // ровно 20:00 МСК — ночь уже текущая
    [InlineData(16, 59, 10, 1, 9, 2, 10, 2)]  // 19:59 МСК — ещё день
    public void Build_FindsCurrentPendingAndNearestShiftLeadShift(
        int hour, int minute,
        int currentDay, int currentPosition,
        int pendingDay, int pendingPosition,
        int nearestDay, int nearestPosition)
    {
        var t0 = Utc(2026, 12, 10, hour, minute);

        var result = CrewCalendar.Build(Shifts(), HistoryStart, t0);

        (result.Current.Date.Day, result.Current.Position).Should().Be((currentDay, currentPosition));
        (result.Pending.Date.Day, result.Pending.Position).Should().Be((pendingDay, pendingPosition));
        (result.NearestShiftLead.Date.Day, result.NearestShiftLead.Position).Should().Be((nearestDay, nearestPosition));
        result.ShiftLeadCrewPosition.Should().Be(pendingPosition);
        result.Current.StartAtUtc.Should().BeOnOrBefore(t0);
        result.Current.EndAtUtc.Should().BeAfter(t0);
        result.Pending.EndAtUtc.Should().BeOnOrBefore(t0);
        result.NearestShiftLead.StartAtUtc.Should().BeAfter(t0);
    }

    [Fact]
    public void Build_SlotsStartAtHistoryStartAreOrderedAndReachHorizon()
    {
        var t0 = Utc(2026, 12, 10, 9, 0);

        var result = CrewCalendar.Build(Shifts(), HistoryStart, t0);

        result.Slots[0].Should().Be(new ShiftSlot(new DateOnly(2026, 12, 5), 1, HistoryStart, HistoryStart.AddHours(12)));
        result.Slots.Should().BeInAscendingOrder(s => s.StartAtUtc);
        result.Slots.Zip(result.Slots.Skip(1)).Should().OnlyContain(p => p.First.EndAtUtc == p.Second.StartAtUtc);
        result.Slots[^1].StartAtUtc.Should().BeAfter(t0.AddDays(30));
        result.Slots.Should().OnlyContain(s => s.StartAtUtc.Kind == DateTimeKind.Utc);
    }

    [Fact]
    public void Build_RejectsScheduleWithoutExactlyTwoShifts()
    {
        var one = new[] { new Shift { StartMinutes = 480, DurationMinutes = 1440, TimeZoneId = "Europe/Moscow" } };

        var act = () => CrewCalendar.Build(one, HistoryStart, Utc(2026, 12, 10, 9, 0));

        act.Should().Throw<InvalidOperationException>().WithMessage("*две смены*");
    }
}
