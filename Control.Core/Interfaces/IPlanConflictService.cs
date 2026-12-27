using Control.Core.DTOs.Planning;
using Control.Core.Policies;

namespace Control.Core.Interfaces;

/// <summary>
/// Конфликты и прогноз просроченных <c>Issued</c> по Id задания (<see cref="OverdueQueue"/>): доска рисует те же
/// отрезки, по которым найдены конфликты, — сама она видит только задания своего окна.
/// </summary>
public sealed record PlanConflictResult(PlanConflictsDto Conflicts,
                                        IReadOnlyDictionary<Guid, OccupancySegment> OverdueForecasts);

/// <summary>
/// Конфликты плана (PZP-07b, ADR-0040): все незавершённые задания, отрезки (<c>TaskOccupancy</c>), порог из
/// <c>PlanningDefaults</c>. Один источник для бейджа, баннера, доски, карточки и списка.
/// </summary>
public interface IPlanConflictService
{
    Task<PlanConflictResult> GetAllAsync(DateTime nowUtc, CancellationToken ct = default);
}
