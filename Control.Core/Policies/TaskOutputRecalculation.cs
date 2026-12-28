namespace Control.Core.Policies;

/// <summary>Цикл задания для пересчёта выпуска. <c>EndTime = null</c> — цикл ещё открыт.</summary>
public sealed record TaskCycleSnapshot(
    Guid Id, DateTime? EndTime, bool IsSuccessful, int Cavities, int? SetupGoodQuantity = null);

/// <summary>Окно закрытого рапорта <c>[Start, FactEnd)</c>, в который вошло задание.</summary>
public sealed record ClosedShiftWindow(DateTime Start, DateTime FactEnd)
{
    /// <summary>Окно по плану смены и моменту закрытия: факт кончается в <c>min(closedAt, end)</c>.</summary>
    public static ClosedShiftWindow Of(DateTime start, DateTime end, DateTime closedAt) =>
        new(start, closedAt < end ? closedAt : end);
}

/// <param name="CycleIds">Циклы, у которых меняется снапшот гнёздности.</param>
/// <param name="OutputQuantity">Выпуск задания после пересчёта.</param>
/// <param name="SuccessfulCycles">Успешные закрытые циклы задания — для расхода литника.</param>
/// <param name="HasChanges">
/// Есть незащищённый успешный закрытый цикл с другой гнёздностью: меняются отлитые детали и расход, а выпуск
/// (у наладочного цикла — годные) может и не измениться (ADR-0044).
/// </param>
/// <param name="HasProtectedCycles">Есть циклы закрытых смен, сохранившие прежнюю гнёздность.</param>
/// <param name="PartsQuantity">Отлито деталей успешными закрытыми циклами, с наладочным браком, — для расхода.</param>
/// <param name="SetupDefectQuantity">Наладочный брак задания после пересчёта, без текущей наладки.</param>
public sealed record TaskOutputRecalculationPlan(
    IReadOnlyList<Guid> CycleIds, int OutputQuantity, int SuccessfulCycles, bool HasChanges, bool HasProtectedCycles,
    int PartsQuantity, int SetupDefectQuantity);

/// <summary>
/// Пересчёт накопленного выпуска по новой гнёздности задания (BL-55, ADR-0043).
/// Циклы закрытых сменных рапортов проверены при закрытии и не меняются.
/// </summary>
public static class TaskOutputRecalculation
{
    /// <param name="currentSetupStartedAt">Начало незавершённой наладки: её брак ещё не оценён.</param>
    public static TaskOutputRecalculationPlan Build(
        IEnumerable<TaskCycleSnapshot> cycles, IReadOnlyCollection<ClosedShiftWindow> closedShifts, int cavities,
        DateTime? currentSetupStartedAt = null)
    {
        var ids = new List<Guid>();
        int output = 0, successful = 0, parts = 0, setupDefect = 0;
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
                var cycleParts = isProtected ? cycle.Cavities : cavities;
                // Наладочный цикл даёт только годные, не больше новой гнёздности (BL-21).
                var quantity = cycle.SetupGoodQuantity is not { } good ? cycleParts
                    : isProtected ? good
                    : Math.Min(good, cavities);
                output += quantity;
                parts += cycleParts;
                if (currentSetupStartedAt == null || cycle.EndTime < currentSetupStartedAt)
                    setupDefect += cycleParts - quantity;
                hasProtected |= isProtected;
                hasChanges |= differs && !isProtected;
            }
            if (differs && !isProtected)
                ids.Add(cycle.Id);
        }

        return new TaskOutputRecalculationPlan(
            ids, output, successful, hasChanges, hasProtected, parts, setupDefect);
    }
}
