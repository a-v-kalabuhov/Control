using FluentAssertions;
using Wintime.Control.Core.Entities;
using Wintime.Control.Core.Policies;

namespace Wintime.Control.Tests.Unit.Policies;

/// <summary>
/// Ночная смена переходит через полночь: после 00:00 она текущая, но относится ко вчерашней дате.
/// Кандидаты ближайшей смены обязаны включать вчерашний виртуальный день.
/// </summary>
public class ShiftPlanCandidateBuilderTests
{
    private static readonly Shift[] DayAndNight =
    {
        new() { StartMinutes = 8 * 60, DurationMinutes = 12 * 60, TimeZoneId = "UTC" },
        new() { StartMinutes = 20 * 60, DurationMinutes = 12 * 60, TimeZoneId = "UTC" }
    };

    private static readonly DateTime AfterMidnight = Utc("2026-11-09T02:00:00Z");
    private static readonly DateOnly FactoryToday = new(2026, 11, 9);

    [Fact]
    public void BuildNearestCandidates_after_midnight_includes_yesterdays_current_night_shift()
    {
        var candidates = ShiftPlanCandidateBuilder.BuildNearestCandidates(
            Array.Empty<ShiftPlanItem>(), Array.Empty<ShiftPlanDay>(), DayAndNight,
            AfterMidnight, FactoryToday, FactoryToday.AddDays(30), CancellationToken.None);

        NearestOfPosition(candidates, 2).StartAtUtc.Should().Be(Utc("2026-11-08T20:00:00Z"));
        NearestOfPosition(candidates, 1).StartAtUtc.Should().Be(Utc("2026-11-09T08:00:00Z"),
            "вчерашний день не должен оборвать поиск сегодняшних позиций");
    }

    [Fact]
    public void BuildNearestCandidates_does_not_duplicate_saved_yesterday()
    {
        var yesterday = ShiftPlanCandidateBuilder.BuildVirtualDay(FactoryToday.AddDays(-1), DayAndNight);
        var saved = yesterday.Items.ToList();
        foreach (var item in saved) item.Id = Guid.NewGuid();

        var candidates = ShiftPlanCandidateBuilder.BuildNearestCandidates(
            saved, Array.Empty<ShiftPlanDay>(), DayAndNight,
            AfterMidnight, FactoryToday, FactoryToday.AddDays(30), CancellationToken.None);

        candidates.Where(i => i.StartAtUtc == Utc("2026-11-08T20:00:00Z")).Should().ContainSingle()
            .Which.Id.Should().Be(saved[1].Id);
    }

    [Fact]
    public void BuildNearestCandidatesForLead_after_midnight_selects_yesterdays_current_night_shift()
    {
        var fallback = new ShiftLeadFallbackSnapshot(
            new Dictionary<int, string> { [2] = "night-lead" }, null, new Dictionary<string, User>());

        var candidates = ShiftPlanCandidateBuilder.BuildNearestCandidatesForLead(
            Array.Empty<ShiftPlanItem>(), Array.Empty<ShiftPlanDay>(), DayAndNight,
            AfterMidnight, FactoryToday, "night-lead", fallback, CancellationToken.None);

        var nearest = NearestShiftSelector.ForLead(candidates, "night-lead", AfterMidnight,
            item => EffectiveShiftLeadResolver.Resolve(item, fallback).Id);
        nearest.Should().NotBeNull();
        nearest!.StartAtUtc.Should().Be(Utc("2026-11-08T20:00:00Z"));
        nearest.Day.ShiftDate.Should().Be(FactoryToday.AddDays(-1));
    }

    private static ShiftPlanItem NearestOfPosition(IEnumerable<ShiftPlanItem> candidates, int position) =>
        candidates.Where(i => i.Position == position)
            .Where(i => i.StartAtUtc <= AfterMidnight && AfterMidnight < i.EndAtUtc)
            .Concat(candidates.Where(i => i.Position == position && AfterMidnight < i.StartAtUtc)
                .OrderBy(i => i.StartAtUtc))
            .First();

    private static DateTime Utc(string value) =>
        DateTime.SpecifyKind(DateTime.Parse(value, null, System.Globalization.DateTimeStyles.AdjustToUniversal),
            DateTimeKind.Utc);
}
