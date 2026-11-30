namespace Wintime.Control.Core.Entities;

// Таблица для телеметрии (COV-фильтрация применяется перед записью).
// PZP-39: повторяющиеся (ImmId, ParameterName) вынесены в справочник TelemetryStreams.
public class Telemetry
{
    public long Id { get; set; } // Bigint для производительности
    public int StreamId { get; set; }
    public DateTime Timestamp { get; set; }
    public decimal? ValueNumeric { get; set; }
    public string? ValueText { get; set; }

    // Navigation
    public TelemetryStream Stream { get; set; } = null!;
}
