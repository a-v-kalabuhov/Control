using Control.Core.DTOs.Report;
using Control.Core.Enums;

namespace Control.Infrastructure.Reports;

/// <summary>Фильтры отчёта «Анализ простоев»; даты — сутки завода.</summary>
/// <param name="OperatorIds">Литейщики: засчитывается только время их назначения. Пусто и без
/// <paramref name="WithoutOperator"/> — отбора нет.</param>
/// <param name="WithoutOperator">Засчитывать время, когда на ТПА никто не назначен.</param>
public sealed record DowntimeReportFilter(
    DateTime DateFrom, DateTime DateTo, IReadOnlyCollection<Guid>? ImmIds, ArchiveFilter Archive,
    IReadOnlyCollection<string>? OperatorIds = null, bool WithoutOperator = false)
{
    public bool ByOperator => WithoutOperator || OperatorIds is { Count: > 0 };
}

/// <summary>Данные выгрузки в Excel: сводка и детали всех причин из одного расчёта.</summary>
/// <param name="Details">Details[i] соответствует Summary.Reasons[i].</param>
/// <param name="TimeZone">Пояс завода: в нём пишутся времена книги.</param>
/// <param name="Operators">Подпись отбора по литейщикам; null — отбора нет.</param>
public sealed record DowntimeReportExport(
    DowntimeReportDto Summary, IReadOnlyList<DowntimeReportDetailsDto> Details, TimeZoneInfo TimeZone,
    string? Operators = null);

public interface IDowntimeReportService
{
    Task<DowntimeReportDto> GetSummaryAsync(DowntimeReportFilter filter, CancellationToken ct = default);

    /// <param name="reasonId">null — простои без причины.</param>
    Task<DowntimeReportDetailsDto> GetDetailsAsync(DowntimeReportFilter filter, DateTime asOf, Guid? reasonId,
        CancellationToken ct = default);

    Task<DowntimeReportExport> GetExportAsync(DowntimeReportFilter filter, CancellationToken ct = default);

    /// <summary>Литейщики для фильтра, в том числе архивные: роль сейчас или назначения на ТПА в прошлом.</summary>
    Task<IReadOnlyList<DowntimeReportOperatorDto>> GetOperatorsAsync(CancellationToken ct = default);
}
