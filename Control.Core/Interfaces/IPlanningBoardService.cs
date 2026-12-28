using Control.Core.DTOs.Planning;

namespace Control.Core.Interfaces;

/// <summary>Прогноз выполнения заказа: момент (UTC), дата по календарю завода, позже ли срока.</summary>
public sealed record OrderForecast(DateTime At, DateOnly Date, bool IsLate);

/// <summary>План-график цеха: по ТПА (PZP-07a) и по заказам (PZP-07e). Вычисляется на лету, окно <c>[from, to)</c> в UTC.</summary>
public interface IPlanningBoardService
{
    Task<PlanningBoardDto> GetBoardAsync(DateTime fromUtc, DateTime toUtc, DateTime now, CancellationToken ct = default);

    /// <param name="orderId">Заказ, который нужен при любом статусе и без заданий в окне.</param>
    Task<OrdersBoardDto> GetOrdersBoardAsync(DateTime fromUtc, DateTime toUtc, DateTime now, Guid? orderId = null,
                                             CancellationToken ct = default);

    /// <summary>Активные заказы с нехваткой заданий или выходом за срок, по сроку — те же, что в предупреждениях план-графика.</summary>
    Task<IReadOnlyList<BoardOrderDto>> GetOrderWarningsAsync(DateTime now, CancellationToken ct = default);

    /// <summary>Прогнозы заказов по тем же правилам, что на план-графике. Заказов без прогноза в ответе нет.</summary>
    Task<IReadOnlyDictionary<Guid, OrderForecast>> GetOrderForecastsAsync(IReadOnlyCollection<Guid> orderIds, DateTime now,
                                                                          CancellationToken ct = default);
}
