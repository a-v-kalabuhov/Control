namespace Control.Core.DTOs.Downtime;

public class StopDowntimeRequestDto
{
    public Guid ImmId { get; set; }
    public DateTime? EndTime { get; set; }
    /// <summary>Наладчик подтвердил завершение простоя, который система закрыла бы сама.</summary>
    public bool ConfirmAutoStop { get; set; }
}