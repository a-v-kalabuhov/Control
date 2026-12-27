using Control.Core.DTOs.Report;
using Control.Core.Enums;

namespace Control.Infrastructure.Reports;

/// <summary>Фильтры отчёта «Простои по причинам»; даты — сутки завода.</summary>
public sealed record DowntimeReportFilter(
    DateTime DateFrom, DateTime DateTo, IReadOnlyCollection<Guid>? ImmIds, ArchiveFilter Archive);

/// <summary>Данные выгрузки в Excel: сводка и детали всех причин из одного расчёта.</summary>
/// <param name="Details">Details[i] соответствует Summary.Reasons[i].</param>
/// <param name="TimeZone">Пояс завода: в нём пишутся времена книги.</param>
public sealed record DowntimeReportExport(
    DowntimeReportDto Summary, IReadOnlyList<DowntimeReportDetailsDto> Details, TimeZoneInfo TimeZone);

public interface IDowntimeReportService
{
    Task<DowntimeReportDto> GetSummaryAsync(DowntimeReportFilter filter, CancellationToken ct = default);

    /// <param name="reasonId">null — простои без причины.</param>
    Task<DowntimeReportDetailsDto> GetDetailsAsync(DowntimeReportFilter filter, DateTime asOf, Guid? reasonId,
        CancellationToken ct = default);

    Task<DowntimeReportExport> GetExportAsync(DowntimeReportFilter filter, CancellationToken ct = default);
}
