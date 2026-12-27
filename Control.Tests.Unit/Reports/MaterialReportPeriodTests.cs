using Control.Core.Entities;
using Control.Infrastructure.Reports;
using FluentAssertions;
using Xunit;

namespace Control.Tests.Unit.Reports;

/// <summary>Границы периода отчёта о расходе материалов (BL-57). МСК = UTC+3, смены 08–20 и 20–08.</summary>
public class MaterialReportPeriodTests
{
    private static readonly Shift[] Shifts =
    [
        new() { StartMinutes = 8 * 60, DurationMinutes = 720, TimeZoneId = "Europe/Moscow" },
        new() { StartMinutes = 20 * 60, DurationMinutes = 720, TimeZoneId = "Europe/Moscow" }
    ];

    private static readonly DateOnly Dec1 = new(2026, 12, 1);
    private static readonly DateOnly Dec2 = new(2026, 12, 2);
    private static readonly DateTime Later = Utc(12, 10, 0);

    private static DateTime Utc(int month, int day, int hour) => new(2026, month, day, hour, 0, 0, DateTimeKind.Utc);

    private static ShiftPlanDay Day(DateOnly date, DateTime firstStart, params ShiftClosureState?[] closures)
    {
        var day = new ShiftPlanDay { ShiftDate = date };
        for (var i = 0; i < closures.Length; i++)
        {
            day.Items.Add(new ShiftPlanItem
            {
                Position = i + 1,
                StartAtUtc = firstStart.AddHours(12 * i),
                EndAtUtc = firstStart.AddHours(12 * (i + 1)),
                Closure = closures[i] is { } state ? new ShiftClosure { State = state } : null
            });
        }
        return day;
    }

    [Fact]
    public void NoSavedDays_UsesSchedule()
    {
        var period = MaterialReportPeriod.Resolve(Dec1, Dec1, [], Shifts, Later);

        period.Should().Be(new MaterialReportPeriod(Utc(12, 1, 5), Utc(12, 2, 5), 2));
        period.StartUtc.Kind.Should().Be(DateTimeKind.Utc);
        period.EndUtc.Kind.Should().Be(DateTimeKind.Utc);
    }

    [Fact]
    public void SavedDay_OverridesSchedule()
    {
        var saved = Day(Dec2, Utc(12, 2, 4), null, null);

        var period = MaterialReportPeriod.Resolve(Dec1, Dec1, [saved], Shifts, Later);

        period.EndUtc.Should().Be(Utc(12, 2, 4));
    }

    [Fact]
    public void AdjacentPeriods_ShareBoundary()
    {
        MaterialReportPeriod.Resolve(Dec1, Dec1, [], Shifts, Later).EndUtc
            .Should().Be(MaterialReportPeriod.Resolve(Dec2, Dec2, [], Shifts, Later).StartUtc);

        var saved = new[] { Day(Dec2, Utc(12, 2, 4), null, null) };
        MaterialReportPeriod.Resolve(Dec1, Dec1, saved, Shifts, Later).EndUtc
            .Should().Be(MaterialReportPeriod.Resolve(Dec2, Dec2, saved, Shifts, Later).StartUtc);
    }

    [Fact]
    public void NoShifts_LocalMidnight()
    {
        var period = MaterialReportPeriod.Resolve(Dec1, Dec1, [], [], Later);

        period.Should().Be(new MaterialReportPeriod(Utc(11, 30, 21), Utc(12, 1, 21), 0));
    }

    [Fact]
    public void Now_ClampsEnd_AndCountsOnlyStartedShifts()
    {
        var period = MaterialReportPeriod.Resolve(Dec1, Dec1, [], Shifts, Utc(12, 1, 10));

        period.EndUtc.Should().Be(Utc(12, 1, 10));
        period.UnclosedShiftCount.Should().Be(1);
    }

    [Fact]
    public void FuturePeriod_IsEmpty()
    {
        var period = MaterialReportPeriod.Resolve(Dec1, new DateOnly(9999, 1, 1), [], Shifts, Utc(11, 1, 0));

        period.EndUtc.Should().Be(period.StartUtc);
        period.UnclosedShiftCount.Should().Be(0);
    }

    [Fact]
    public void ClosedShift_NotCounted_DraftCounted()
    {
        var saved = Day(Dec1, Utc(12, 1, 5), ShiftClosureState.Closed, ShiftClosureState.Draft);

        var period = MaterialReportPeriod.Resolve(Dec1, Dec1, [saved], Shifts, Later);

        period.UnclosedShiftCount.Should().Be(1);
    }
}
