using Control.Core.DTOs.Report;

namespace Control.Infrastructure.Reports;

public interface IMaterialConsumptionReportService
{
    /// <summary>Отчёт о расходе материалов за даты смен <c>[dateFrom, dateTo]</c> (BL-57).</summary>
    /// <exception cref="ArgumentException">Начало периода позже окончания.</exception>
    Task<MaterialConsumptionReportDto> GetAsync(DateOnly dateFrom, DateOnly dateTo, CancellationToken ct = default);
}
