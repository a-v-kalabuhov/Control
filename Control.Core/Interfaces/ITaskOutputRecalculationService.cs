using Control.Core.Entities;
using Control.Core.Policies;

namespace Control.Core.Interfaces;

/// <summary>Пересчёт накопленного выпуска при исправлении гнёздности задания (BL-55, ADR-0043).</summary>
public interface ITaskOutputRecalculationService
{
    /// <summary>Что изменит пересчёт по текущему <see cref="ShiftTask.Cavities"/>; БД не меняет.</summary>
    Task<TaskOutputRecalculationPlan> PreviewAsync(ShiftTask task, CancellationToken ct = default);

    /// <summary>
    /// Одной транзакцией сохраняет изменения контекста, снапшоты циклов, выпуск и расход задания.
    /// Выпуск меньше внесённого брака — <c>DomainException</c>.
    /// Вызывающий держит <c>ImmCycleGate</c> ТПА задания и читает задание уже внутри него (BL-21).
    /// </summary>
    Task SaveWithRecalculationAsync(
        ShiftTask task, int previousCavities, string? userId, CancellationToken ct = default);
}
