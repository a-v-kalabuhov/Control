using Wintime.Control.Core.Entities;
using Wintime.Control.Core.Policies;

namespace Wintime.Control.DemoTools.Planning;

public sealed record CrewCalendarResult(
    IReadOnlyList<ShiftSlot> Slots,
    ShiftSlot Pending,
    ShiftSlot Current,
    ShiftSlot NearestShiftLead,
    int ShiftLeadCrewPosition);

/// <summary>
/// Смены демо от начала истории до горизонта плана и особые смены на момент t0.
/// Две постоянные бригады без чередования: бригада shiftlead закреплена за позицией смены,
/// которая последней завершилась к t0 (её pending закрывают вживую, UC-В4).
/// </summary>
public static class CrewCalendar
{
    public const int HorizonDays = 31;

    public static CrewCalendarResult Build(
        IReadOnlyCollection<Shift> shifts, DateTime historyStartUtc, DateTime t0Utc)
    {
        if (shifts.Count != 2)
            throw new InvalidOperationException(
                $"Демо рассчитано на две смены в сутках, в графике смен: {shifts.Count}");

        var tz = TimeZoneInfo.FindSystemTimeZoneById(
            shifts.OrderBy(s => s.StartMinutes).First().TimeZoneId);
        var firstDate = DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(historyStartUtc, tz)).AddDays(-1);
        var lastDate = DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(t0Utc, tz)).AddDays(HorizonDays);

        var slots = new List<ShiftSlot>();
        for (var date = firstDate; date <= lastDate; date = date.AddDays(1))
        {
            var shiftDate = date;
            slots.AddRange(ShiftWindowCalculator.Build(shiftDate, shifts)
                .Select(w => new ShiftSlot(shiftDate, w.Position, w.StartAtUtc, w.EndAtUtc)));
        }
        slots = slots.Where(s => s.StartAtUtc >= historyStartUtc).OrderBy(s => s.StartAtUtc).ToList();

        var current = slots.SingleOrDefault(s => s.StartAtUtc <= t0Utc && t0Utc < s.EndAtUtc)
            ?? throw new InvalidOperationException("На момент t0 нет текущей смены: график не покрывает сутки");
        var pending = slots.LastOrDefault(s => s.EndAtUtc <= t0Utc)
            ?? throw new InvalidOperationException("До t0 не завершилась ни одна смена: история короче смены");
        var nearest = slots.First(s => s.StartAtUtc > t0Utc && s.Position == pending.Position);

        return new CrewCalendarResult(slots, pending, current, nearest, pending.Position);
    }
}
