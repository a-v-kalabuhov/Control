namespace Control.Core.DTOs.Order;

public class OrderDetailsDto : OrderDto
{
    // Покрытие заказа заданиями — по правилам план-графика (OrderCoverage, PZP-07e)
    /// <summary>Годные завершённых заданий.</summary>
    public int FinishedGoodQuantity { get; set; }
    /// <summary>План незавершённых заданий.</summary>
    public int UnfinishedPlanQuantity { get; set; }
    /// <summary>Сколько деталей не хватает в плане до количества заказа; у неактивного заказа — 0.</summary>
    public int ShortageQuantity { get; set; }

    public List<OrderTaskSummaryDto> Tasks { get; set; } = new();
}
