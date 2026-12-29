using FluentAssertions;
using Control.Core.Entities;
using Control.Core.Policies;
using Xunit;

namespace Control.Tests.Unit.Policies;

public class CurrentShiftPlanItemTests
{
    private static readonly DateOnly Today = new(2026, 12, 29);

    private static readonly Shift[] RoundTheClock =
    [
        new() { StartMinutes = 8 * 60, DurationMinutes = 12 * 60, TimeZoneId = "Europe/Moscow" },
        new() { StartMinutes = 20 * 60, DurationMinutes = 12 * 60, TimeZoneId = "Europe/Moscow" }
    ];

    /// <summary>Московское время сегодняшнего заводского дня (UTC+3).</summary>
    private static DateTime Msk(int hour) =>
        new DateTime(2026, 12, 29, 0, 0, 0, DateTimeKind.Utc).AddHours(hour - 3);

    [Theory]
    [InlineData(10, 1, 0)]
    [InlineData(2, 2, -1)]
    [InlineData(20, 2, 0)]
    public void Finds_virtual_position_containing_now(int mskHour, int position, int dayOffset)
    {
        var item = CurrentShiftPlanItem.Find([], RoundTheClock, Today, Msk(mskHour));

        item.Should().NotBeNull();
        item!.Position.Should().Be(position);
        item.Day.ShiftDate.Should().Be(Today.AddDays(dayOffset));
    }

    [Fact]
    public void Saved_day_wins_over_virtual()
    {
        var day = ShiftPlanCandidateBuilder.BuildVirtualDay(Today, RoundTheClock);
        day.Items[0].ShiftLeadId = "lead";

        var item = CurrentShiftPlanItem.Find([day], RoundTheClock, Today, Msk(10));

        item!.Id.Should().Be(day.Items[0].Id);
        item.ShiftLeadId.Should().Be("lead");
    }

    [Fact]
    public void Outside_working_intervals_returns_null()
    {
        Shift[] dayOnly = [new() { StartMinutes = 8 * 60, DurationMinutes = 9 * 60, TimeZoneId = "Europe/Moscow" }];

        CurrentShiftPlanItem.Find([], dayOnly, Today, Msk(18)).Should().BeNull();
    }

    [Fact]
    public void No_shifts_returns_null() =>
        CurrentShiftPlanItem.Find([], [], Today, Msk(10)).Should().BeNull();
}
