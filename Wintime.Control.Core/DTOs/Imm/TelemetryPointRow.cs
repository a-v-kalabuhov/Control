namespace Wintime.Control.Core.DTOs.Imm;

/// <summary>Строка результата SQL-запроса телеметрии окна/carry-in (PZP-39). Имена колонок = именам свойств.</summary>
public sealed class TelemetryPointRow
{
    public int StreamId { get; set; }
    public DateTime Timestamp { get; set; }
    public decimal? ValueNumeric { get; set; }
    public string? ValueText { get; set; }
}
