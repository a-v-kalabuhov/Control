namespace Control.Core.Policies;

/// <summary>Цикл задания для пересчёта выпуска. <c>EndTime = null</c> — цикл ещё открыт.</summary>
public sealed record TaskCycleSnapshot(Guid Id, DateTime? EndTime, bool IsSuccessful, int Cavities);

/// <summary>Окно закрытого рапорта <c>[Start, FactEnd)</c>, в который вошло задание.</summary>
public sealed record ClosedShiftWindow(DateTime Start, DateTime FactEnd);

/// <param name="CycleIds">Циклы, у которых меняется снапшот гнёздности.</param>
/// <param name="OutputQuantity">Выпуск задания после пересчёта.</param>
/// <param name="SuccessfulCycles">Успешные закрытые циклы задания — для расхода литника.</param>
/// <param name="HasChanges">Есть успешный закрытый цикл, выпуск которого меняется.</param>
/// <param name="HasProtectedCycles">Есть циклы закрытых смен, сохранившие прежнюю гнёздность.</param>
public sealed record TaskOutputRecalculationPlan(
    IReadOnlyList<Guid> CycleIds, int OutputQuantity, int SuccessfulCycles, bool HasChanges, bool HasProtectedCycles);

/// <summary>
/// Пересчёт накопленного выпуска по новой гнёздности задания (BL-55, ADR-0043).
/// Циклы закрытых сменных рапортов проверены при закрытии и не меняются.
/// </summary>
public static class TaskOutputRecalculation
{
    public static TaskOutputRecalculationPlan Build(
        IEnumerable<TaskCycleSnapshot> cycles, IReadOnlyCollection<ClosedShiftWindow> closedShifts, int cavities)
    {
        var ids = new List<Guid>();
        int output = 0, successful = 0;
        bool hasChanges = false, hasProtected = false;

        foreach (var cycle in cycles)
        {
            var counted = cycle.IsSuccessful && cycle.EndTime != null;
            var differs = cycle.Cavities != cavities;
            var isProtected = differs && cycle.EndTime is { } end
                && closedShifts.Any(s => end >= s.Start && end < s.FactEnd);

            if (counted)
            {
                successful++;
                output += isProtected ? cycle.Cavities : cavities;
                hasProtected |= isProtected;
                hasChanges |= differs && !isProtected;
            }
            if (differs && !isProtected)
                ids.Add(cycle.Id);
        }

        return new TaskOutputRecalculationPlan(ids, output, successful, hasChanges, hasProtected);
    }
}
