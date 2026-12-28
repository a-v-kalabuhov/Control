using Control.Core.Enums;

namespace Control.Core.DTOs.Planning;

/// <summary>План-график по заказам (PZP-07e): доска цеха и заказы. Задания заказа на доске — по <c>TaskDto.OrderId</c>.</summary>
public class OrdersBoardDto
{
    public PlanningBoardDto Board { get; set; } = null!;
    /// <summary>Все активные заказы и прочие с заданиями на доске; по сроку, затем по номеру.</summary>
    public List<BoardOrderDto> Orders { get; set; } = new();
}

public class BoardOrderDto
{
    public Guid Id { get; set; }
    public string Number { get; set; } = string.Empty;
    /// <summary>Даты заказа и срока — по календарю завода.</summary>
    public DateOnly? OrderDate { get; set; }
    public DateOnly DueDate { get; set; }
    /// <summary>Начало даты срока по поясу завода, UTC: к этому моменту заказ уже должен быть выполнен.</summary>
    public DateTime DueAt { get; set; }
    public string? Customer { get; set; }
    public string? ProductArticle { get; set; }
    public string? ProductName { get; set; }
    public int Quantity { get; set; }
    public OrderStatus Status { get; set; }
    public int GoodQuantity { get; set; }
    /// <summary>Годные завершённых заданий + план незавершённых.</summary>
    public int CoveredQuantity { get; set; }
    /// <summary>Не покрыто заданиями, шт; у неактивного заказа — 0.</summary>
    public int ShortageQuantity { get; set; }
    /// <summary>Наибольший выход задания за срок; <c>null</c> — все в срок или заказ неактивен.</summary>
    public long? LateSeconds { get; set; }
    /// <summary>Прогноз выполнения заказа, UTC; <c>null</c> — заказ неактивен, заданий не хватает или уже всё выпущено.</summary>
    public DateTime? ForecastAt { get; set; }
    /// <summary>Дата прогноза по календарю завода.</summary>
    public DateOnly? ForecastDate { get; set; }
    /// <summary>Все задания заказа, в том числе вне окна доски, по времени окончания.</summary>
    public List<BoardOrderTaskDto> Tasks { get; set; } = new();
}

public class BoardOrderTaskDto
{
    public Guid TaskId { get; set; }
    public DateTime EndAt { get; set; }
    /// <summary>Доля задания от количества заказа по плану, %.</summary>
    public double PlanPercent { get; set; }
    /// <summary>То же по годным; только у завершённого задания.</summary>
    public double? FactPercent { get; set; }
    /// <summary>Нарастающее покрытие заказа к окончанию этого задания, %.</summary>
    public double TotalPercent { get; set; }
    public bool IsLate { get; set; }
}
