using Control.Core.DTOs.Planning;

namespace Control.Core.Interfaces;

/// <summary>План-график цеха: по ТПА (PZP-07a) и по заказам (PZP-07e). Вычисляется на лету, окно <c>[from, to)</c> в UTC.</summary>
public interface IPlanningBoardService
{
    Task<PlanningBoardDto> GetBoardAsync(DateTime fromUtc, DateTime toUtc, DateTime now, CancellationToken ct = default);

    /// <param name="orderId">Заказ, который нужен при любом статусе и без заданий в окне.</param>
    Task<OrdersBoardDto> GetOrdersBoardAsync(DateTime fromUtc, DateTime toUtc, DateTime now, Guid? orderId = null,
                                             CancellationToken ct = default);
}
