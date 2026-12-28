using Control.Core.DTOs.Tasks;

namespace Control.Core.Interfaces;

/// <summary>
/// Операции наладки с учётом её циклов (BL-21). <c>null</c>/<c>false</c> — задания нет.
/// Недопустимый статус или значение — <c>DomainException</c>.
/// </summary>
public interface ISetupService
{
    /// <summary>Наладка на момент <paramref name="completedAtUtc"/> (в «Наладке») либо завершённая (в «Работе»).</summary>
    Task<SetupSummaryDto?> GetSummaryAsync(Guid id, DateTime? completedAtUtc, CancellationToken ct = default);

    Task<bool> CompleteAsync(Guid id, DateTime? completedAtUtc, int? good, CancellationToken ct = default);

    Task<bool> CancelAsync(Guid id, CancellationToken ct = default);

    Task<bool> CloseAsync(Guid id, string? reason, CancellationToken ct = default);

    /// <summary>Исправить число годных завершённой наладки; после закрытия смены — <c>SetupGoodLockedException</c>.</summary>
    Task<bool> SetGoodAsync(Guid id, int good, CancellationToken ct = default);
}
