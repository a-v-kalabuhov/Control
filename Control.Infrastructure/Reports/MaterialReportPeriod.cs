using Control.Core.Entities;
using Control.Core.Policies;

namespace Control.Infrastructure.Reports;

/// <summary>
/// Период отчёта о расходе материалов (BL-57): даты смен <c>[dateFrom, dateTo]</c> в UTC —
/// <c>[B(dateFrom), min(B(dateTo + 1), now))</c>, где <c>B(d)</c> — начало первой смены даты.
/// </summary>
/// <param name="UnclosedShiftCount">Уже начавшиеся смены периода без закрытого рапорта.</param>
internal sealed record MaterialReportPeriod(DateTime StartUtc, DateTime EndUtc, int UnclosedShiftCount)
{
    /// <param name="savedDays">Сохранённые дни плана за <c>[dateFrom, dateTo + 1]</c> с позициями и рапортами.</param>
    public static MaterialReportPeriod Resolve(DateOnly dateFrom, DateOnly dateTo,
        IReadOnlyCollection<ShiftPlanDay> savedDays, IReadOnlyCollection<Shift> shifts, DateTime nowUtc)
    {
        var saved = savedDays.Where(d => d.Items.Count > 0).ToDictionary(d => d.ShiftDate);
        var zone = TimeZoneInfo.FindSystemTimeZoneById(
            shifts.MinBy(s => s.StartMinutes)?.TimeZoneId ?? FactoryCalendar.DefaultTimeZoneId);

        DateTime Boundary(DateOnly date)
        {
            if (saved.TryGetValue(date, out var day))
                return day.Items.Min(i => i.StartAtUtc);

            return ShiftWindowCalculator.Build(date, shifts).FirstOrDefault()?.StartAtUtc
                   ?? FactoryCalendar.DayStartUtc(date.ToDateTime(TimeOnly.MinValue), zone);
        }

        var start = Boundary(dateFrom);
        var next = Boundary(dateTo.AddDays(1));
        var end = next < nowUtc ? next : nowUtc;
        if (end < start)
            end = start;

        // Позже завтрашней заводской даты начавшихся смен нет: далёкий dateTo не удлиняет обход.
        var tomorrow = DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(nowUtc, zone)).AddDays(1);
        var last = dateTo < tomorrow ? dateTo : tomorrow;

        var unclosed = 0;
        for (var date = dateFrom; date <= last; date = date.AddDays(1))
        {
            unclosed += saved.TryGetValue(date, out var day)
                ? day.Items.Count(i => i.StartAtUtc <= nowUtc && i.Closure?.State != ShiftClosureState.Closed)
                : ShiftWindowCalculator.Build(date, shifts).Count(w => w.StartAtUtc <= nowUtc);
        }

        return new MaterialReportPeriod(start, end, unclosed);
    }
}
