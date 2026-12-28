using Control.Core.Enums;

namespace Control.Core.DTOs.Report;

public class ExportReportRequestDto
{
    public string ReportType { get; set; } = string.Empty; // Daily, Equipment, Assets, Materials, Downtimes
    public string? AssetSubType { get; set; }              // Molds, Personnel (for Assets report)
    public DateTime DateFrom { get; set; }
    public DateTime DateTo { get; set; }
    public List<Guid>? ImmIds { get; set; }
    public Guid? ShiftId { get; set; }
    public ArchiveFilter Archive { get; set; } = ArchiveFilter.Exclude; // для Equipment и Downtimes
    public List<string>? OperatorIds { get; set; }         // для Downtimes
    public bool WithoutOperator { get; set; }              // для Downtimes: время без назначенного литейщика
}
