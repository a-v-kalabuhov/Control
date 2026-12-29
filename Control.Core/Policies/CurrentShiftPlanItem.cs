using Control.Core.Entities;

namespace Control.Core.Policies;

/// <summary>
/// MUN-09: позиция графика, идущая сейчас. Вне рабочих интервалов её нет — в отличие от
/// <see cref="CurrentShiftWindow"/>. День не материализуется.
/// </summary>
public static class CurrentShiftPlanItem
{
    /// <summary>
    /// Позиция, в чьё окно <c>[StartAtUtc, EndAtUtc)</c> попадает <paramref name="nowUtc"/>: вчерашний и
    /// сегодняшний заводские дни, сохранённый день важнее виртуального. Несколько — ранняя по
    /// <c>StartAtUtc</c>, затем по <c>Position</c>.
    /// </summary>
    public static ShiftPlanItem? Find(IReadOnlyCollection<ShiftPlanDay> savedDays, IReadOnlyCollection<Shift> shifts,
        DateOnly factoryToday, DateTime nowUtc) =>
        new[] { factoryToday.AddDays(-1), factoryToday }
            .SelectMany(date => (savedDays.FirstOrDefault(d => d.ShiftDate == date)
                                 ?? ShiftPlanCandidateBuilder.BuildVirtualDay(date, shifts)).Items)
            .Where(i => i.StartAtUtc <= nowUtc && nowUtc < i.EndAtUtc)
            .OrderBy(i => i.StartAtUtc)
            .ThenBy(i => i.Position)
            .FirstOrDefault();
}
