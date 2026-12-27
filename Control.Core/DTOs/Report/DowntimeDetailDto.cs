namespace Control.Core.DTOs.Report;

public class DowntimeDetailDto
{
    /// <summary>null — причина не указана.</summary>
    public string? ReasonName { get; set; }
    public int DurationSeconds { get; set; }
}