using Control.Core.Entities;
using Control.Core.Policies;

namespace Control.Infrastructure.Reports;

/// <summary>
/// Столбец потребности: смена и момент <c>UntilUtc</c>, до которого к ней относится выпуск, — начало следующей
/// смены. Так разрыв между сменами не теряет сырьё, а перекрытие смен не считает его дважды.
/// </summary>
internal sealed record DemandShift(DateOnly ShiftDate, int? Number, DateTime StartUtc, DateTime EndUtc,
    string TimeZoneId, DateTime UntilUtc);

/// <summary>Смены за даты (BL-54): по сохранённому плану смен, иначе по текущему графику.</summary>
internal static class MaterialDemandPeriod
{
    /// <param name="savedDays">Сохранённые дни плана за <c>[dateFrom, dateTo + 1]</c> с позициями.</param>
    public static IReadOnlyList<DemandShift> Shifts(DateOnly dateFrom, DateOnly dateTo,
        IReadOnlyCollection<ShiftPlanDay> savedDays, IReadOnlyCollection<Shift> shifts, TimeZoneInfo zone)
    {
        var saved = savedDays.Where(d => d.Items.Count > 0).ToDictionary(d => d.ShiftDate);

        IEnumerable<DemandShift> OnDate(DateOnly date)
        {
            if (saved.TryGetValue(date, out var day))
                return day.Items.Select(i =>
                    new DemandShift(date, i.Position, i.StartAtUtc, i.EndAtUtc, i.TimeZoneId, i.EndAtUtc));
            if (shifts.Count > 0)
                return ShiftWindowCalculator.Build(date, shifts).Select(w =>
                    new DemandShift(date, w.Position, w.StartAtUtc, w.EndAtUtc, w.TimeZoneId, w.EndAtUtc));

            var start = DayStart(date);
            var end = DayStart(date.AddDays(1));
            return new[] { new DemandShift(date, null, start, end, zone.Id, end) };
        }

        DateTime DayStart(DateOnly date) =>
            FactoryCalendar.DayStartUtc(date.ToDateTime(TimeOnly.MinValue), zone);

        var result = new List<DemandShift>();
        for (var date = dateFrom; date <= dateTo; date = date.AddDays(1))
            result.AddRange(OnDate(date));
        result = result.OrderBy(s => s.StartUtc).ThenBy(s => s.Number).ToList();

        var next = OnDate(dateTo.AddDays(1)).Min(s => s.StartUtc);
        for (var i = result.Count - 1; i >= 0; i--)
        {
            result[i] = result[i] with { UntilUtc = next > result[i].StartUtc ? next : result[i].StartUtc };
            next = result[i].StartUtc;
        }
        return result;
    }
}
