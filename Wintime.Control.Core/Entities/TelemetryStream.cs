namespace Wintime.Control.Core.Entities;

/// <summary>
/// Поток телеметрии: пара «ТПА + сигнал» (PZP-39). Неизменяем и не удаляется
/// при очистке истории телеметрии; физически удаляется только каскадом при удалении ТПА.
/// </summary>
public class TelemetryStream
{
    public int Id { get; set; }
    public Guid ImmId { get; set; }
    public string ParameterName { get; set; } = string.Empty;

    // Navigation
    public Imm Imm { get; set; } = null!;
    public ICollection<Telemetry> Telemetry { get; set; } = new List<Telemetry>();
}
