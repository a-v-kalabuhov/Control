using Control.Core.DTOs.Report;
using Control.Core.Enums;

namespace Control.Infrastructure.Reports;

/// <summary>Фильтры отчёта «Простои по причинам»; даты — сутки завода.</summary>
public sealed record DowntimeReportFilter(
    DateTime DateFrom, DateTime DateTo, IReadOnlyCollection<Guid>? ImmIds, ArchiveFilter Archive);

public interface IDowntimeReportService
{
    Task<DowntimeReportDto> GetSummaryAsync(DowntimeReportFilter filter, CancellationToken ct = default);

    /// <param name="reasonId">null — простои без причины.</param>
    Task<DowntimeReportDetailsDto> GetDetailsAsync(DowntimeReportFilter filter, DateTime asOf, Guid? reasonId,
        CancellationToken ct = default);
}
