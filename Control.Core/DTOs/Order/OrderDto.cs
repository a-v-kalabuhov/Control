using Control.Core.Enums;

namespace Control.Core.DTOs.Order;

public class OrderDto
{
    public Guid Id { get; set; }
    public string Number { get; set; } = string.Empty;
    public string? Customer { get; set; }
    public DateTime? OrderDate { get; set; }
    public DateTime DueDate { get; set; }
    public Guid ProductId { get; set; }                 // изделие заказа (PZP-19)
    public string? ProductFullArticle { get; set; }
    public string? ProductName { get; set; }
    public Guid ProductTypeId { get; set; }             // тип — через изделие
    public string? ProductTypeName { get; set; }
    public int Quantity { get; set; }
    public OrderStatus Status { get; set; }
    public string? Note { get; set; }
    // Агрегаты прогресса (derive-on-read)
    public int ProducedQuantity { get; set; }   // Σ ActualQuantity
    public int DefectQuantity { get; set; }      // Σ DefectQuantity
    public int GoodQuantity { get; set; }        // Σ(Actual − Defect)
    // Σ брак при наладке по заданиям заказа, без текущих незавершённых наладок; в выпуск и DefectQuantity
    // не входит, из годных не вычитается (BL-21).
    public int SetupDefectQuantity { get; set; }
    public decimal ProgressPercent { get; set; } // GoodQuantity / Quantity * 100 (не капается)
    public int TaskCount { get; set; }
    /// <summary>Прогнозная дата выполнения по календарю завода — как на план-графике (PZP-07e); <c>null</c> — прогноза нет.</summary>
    public DateOnly? ForecastDate { get; set; }
    /// <summary>Прогноз позже начала даты срока.</summary>
    public bool ForecastIsLate { get; set; }
    public DateTime CreatedAt { get; set; }
}
