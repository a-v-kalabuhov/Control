using System.Net;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Control.Core.DTOs.Report;
using Control.Core.Enums;
using Control.Infrastructure.Reports;
using Control.Shared.Constants;

namespace Control.API.Controllers;

[ApiController]
[Route("api/[controller]")]
[Authorize]
public class ReportsController : ControllerBase
{
    private readonly IReportService _reportService;
    private readonly IPdfReportService _pdfService;
    private readonly IMaterialConsumptionReportService _materialReportService;
    private readonly IDowntimeReportService _downtimeReportService;

    public ReportsController(IReportService reportService, IPdfReportService pdfService,
        IMaterialConsumptionReportService materialReportService, IDowntimeReportService downtimeReportService)
    {
        _downtimeReportService = downtimeReportService;
        _materialReportService = materialReportService;
        _reportService = reportService;
        _pdfService = pdfService;
    }

    /// <summary>
    /// Отчёт "Картина рабочего дня"
    /// </summary>
    [HttpGet("daily")]
    [Authorize(Roles = $"{Roles.Admin},{Roles.Manager},{Roles.Observer}")]
    public async Task<ActionResult<DailyReportDto>> GetDailyReport(
        [FromQuery] DateTime date,
        [FromQuery] Guid? immId = null,
        [FromQuery] Guid? shiftId = null)
    {
        try
        {
            var report = await _reportService.GetDailyReportAsync(date, immId, shiftId);
            return Ok(report);
        }
        catch (Exception ex)
        {
            return StatusCode(500, new { error = "Ошибка генерации отчёта", message = ex.Message });
        }
    }

    /// <summary>
    /// Отчёт "Производительность оборудования"
    /// </summary>
    [HttpGet("equipment")]
    [Authorize(Roles = $"{Roles.Admin},{Roles.Manager},{Roles.Observer}")]
    public async Task<ActionResult<EquipmentReportDto>> GetEquipmentReport(
        [FromQuery] DateTime dateFrom,
        [FromQuery] DateTime dateTo,
        [FromQuery] List<Guid>? immIds = null,
        [FromQuery] ArchiveFilter archive = ArchiveFilter.Exclude)
    {
        try
        {
            var report = await _reportService.GetEquipmentReportAsync(dateFrom, dateTo, immIds, archive, HttpContext.RequestAborted);
            return Ok(report);
        }
        catch (ArgumentException ex)
        {
            return BadRequest(new { error = "Некорректные параметры отчёта", message = ex.Message });
        }
        catch (Exception ex)
        {
            return StatusCode(500, new { error = "Ошибка генерации отчёта", message = ex.Message });
        }
    }

    /// <summary>
    /// Отчёт "Расход материалов" (BL-57)
    /// </summary>
    [HttpGet("materials")]
    [Authorize(Roles = $"{Roles.Admin},{Roles.Manager},{Roles.Observer}")]
    public async Task<ActionResult<MaterialConsumptionReportDto>> GetMaterialsReport(
        [FromQuery, BindRequired] DateTime dateFrom,
        [FromQuery, BindRequired] DateTime dateTo)
    {
        try
        {
            var report = await _materialReportService.GetAsync(
                DateOnly.FromDateTime(dateFrom), DateOnly.FromDateTime(dateTo), HttpContext.RequestAborted);
            return Ok(report);
        }
        catch (ArgumentException ex)
        {
            return BadRequest(new { error = "Некорректные параметры отчёта", message = ex.Message });
        }
        catch (Exception ex)
        {
            return StatusCode(500, new { error = "Ошибка генерации отчёта", message = ex.Message });
        }
    }

    /// <summary>
    /// Отчёт "Анализ простоев" (BL-16): сводка
    /// </summary>
    [HttpGet("downtimes")]
    [Authorize(Roles = $"{Roles.Admin},{Roles.Manager},{Roles.Observer}")]
    public async Task<ActionResult<DowntimeReportDto>> GetDowntimeReport(
        [FromQuery, BindRequired] DateTime dateFrom,
        [FromQuery, BindRequired] DateTime dateTo,
        [FromQuery] List<Guid>? immIds = null,
        [FromQuery] ArchiveFilter archive = ArchiveFilter.Exclude,
        [FromQuery] List<string>? operatorIds = null,
        [FromQuery] bool withoutOperator = false)
    {
        try
        {
            var report = await _downtimeReportService.GetSummaryAsync(
                new DowntimeReportFilter(dateFrom, dateTo, immIds, archive, operatorIds, withoutOperator), HttpContext.RequestAborted);
            return Ok(report);
        }
        catch (ArgumentException ex)
        {
            return BadRequest(new { error = "Некорректные параметры отчёта", message = ex.Message });
        }
        catch (Exception ex)
        {
            return StatusCode(500, new { error = "Ошибка генерации отчёта", message = ex.Message });
        }
    }

    /// <summary>
    /// Отчёт "Анализ простоев" (BL-16): ТПА и простои одной причины
    /// </summary>
    [HttpGet("downtimes/details")]
    [Authorize(Roles = $"{Roles.Admin},{Roles.Manager},{Roles.Observer}")]
    public async Task<ActionResult<DowntimeReportDetailsDto>> GetDowntimeReportDetails(
        [FromQuery, BindRequired] DateTime dateFrom,
        [FromQuery, BindRequired] DateTime dateTo,
        [FromQuery, BindRequired] DateTime asOf,
        [FromQuery] List<Guid>? immIds = null,
        [FromQuery] ArchiveFilter archive = ArchiveFilter.Exclude,
        [FromQuery] Guid? reasonId = null,
        [FromQuery] bool withoutReason = false,
        [FromQuery] List<string>? operatorIds = null,
        [FromQuery] bool withoutOperator = false)
    {
        if (reasonId.HasValue == withoutReason)
            return BadRequest(new { error = "Некорректные параметры отчёта", message = "Укажите либо reasonId, либо withoutReason=true" });

        try
        {
            var details = await _downtimeReportService.GetDetailsAsync(
                new DowntimeReportFilter(dateFrom, dateTo, immIds, archive, operatorIds, withoutOperator), asOf, reasonId, HttpContext.RequestAborted);
            return Ok(details);
        }
        catch (ArgumentException ex)
        {
            return BadRequest(new { error = "Некорректные параметры отчёта", message = ex.Message });
        }
        catch (Exception ex)
        {
            return StatusCode(500, new { error = "Ошибка генерации отчёта", message = ex.Message });
        }
    }

    /// <summary>
    /// Отчёт "Анализ простоев": литейщики для фильтра
    /// </summary>
    [HttpGet("downtimes/operators")]
    [Authorize(Roles = $"{Roles.Admin},{Roles.Manager},{Roles.Observer}")]
    public async Task<ActionResult<IReadOnlyList<DowntimeReportOperatorDto>>> GetDowntimeReportOperators(CancellationToken ct) =>
        Ok(await _downtimeReportService.GetOperatorsAsync(ct));

    /// <summary>
    /// Отчёт "Активы цеха"
    /// </summary>
    [HttpGet("assets")]
    [Authorize(Roles = $"{Roles.Admin},{Roles.Manager},{Roles.Observer}")]
    public async Task<ActionResult<AssetsReportDto>> GetAssetsReport(
        [FromQuery] DateTime dateFrom,
        [FromQuery] DateTime dateTo,
        [FromQuery] string reportType)
    {
        try
        {
            var report = await _reportService.GetAssetsReportAsync(dateFrom, dateTo, reportType);
            return Ok(report);
        }
        catch (Exception ex)
        {
            return StatusCode(500, new { error = "Ошибка генерации отчёта", message = ex.Message });
        }
    }

    /// <summary>
    /// Экспорт отчёта в Excel
    /// </summary>
    [HttpPost("export/excel")]
    [Authorize(Roles = $"{Roles.Admin},{Roles.Manager},{Roles.Observer}")]
    public async Task<IActionResult> ExportReportExcel([FromBody] ExportReportRequestDto request)
    {
        try
        {
            object reportData = request.ReportType.ToLower() switch
            {
                "daily" => await _reportService.GetDailyReportAsync(request.DateFrom, request.ImmIds?.FirstOrDefault(), request.ShiftId),
                "equipment" => await _reportService.GetEquipmentReportAsync(request.DateFrom, request.DateTo, request.ImmIds, request.Archive, HttpContext.RequestAborted),
                "assets" => await _reportService.GetAssetsReportAsync(request.DateFrom, request.DateTo, request.AssetSubType ?? "Molds"),
                "materials" => await _materialReportService.GetAsync(
                    DateOnly.FromDateTime(request.DateFrom), DateOnly.FromDateTime(request.DateTo), HttpContext.RequestAborted),
                "downtimes" => await _downtimeReportService.GetExportAsync(
                    new DowntimeReportFilter(request.DateFrom, request.DateTo, request.ImmIds, request.Archive,
                        request.OperatorIds, request.WithoutOperator),
                    HttpContext.RequestAborted),
                _ => throw new ArgumentException("Неизвестный тип отчёта")
            };

            var excelBytes = await _reportService.ExportToExcelAsync(reportData, request.ReportType);

            return File(excelBytes, "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", 
                $"Report_{request.ReportType}_{request.DateFrom:yyyyMMdd}.xlsx");
        }
        catch (ArgumentException ex)
        {
            return BadRequest(new { error = "Некорректные параметры отчёта", message = ex.Message });
        }
        catch (Exception ex)
        {
            return StatusCode(500, new { error = "Ошибка экспорта", message = ex.Message });
        }
    }

    /// <summary>
    /// Экспорт отчёта в PDF
    /// </summary>
    [HttpPost("export/pdf")]
    [Authorize(Roles = $"{Roles.Admin},{Roles.Manager},{Roles.Observer}")]
    public async Task<IActionResult> ExportReportPdf([FromBody] ExportReportRequestDto request)
    {
        try
        {
            object report = request.ReportType.ToLower() switch
            {
                "daily" => await _reportService.GetDailyReportAsync(request.DateFrom, request.ImmIds?.FirstOrDefault(), request.ShiftId),
                "equipment" => await _reportService.GetEquipmentReportAsync(request.DateFrom, request.DateTo, request.ImmIds, request.Archive, HttpContext.RequestAborted),
                "assets" => await _reportService.GetAssetsReportAsync(request.DateFrom, request.DateTo, request.AssetSubType ?? "Molds"),
                _ => throw new ArgumentException("Неизвестный тип отчёта")
            };

            var pdfBytes = request.ReportType.ToLower() switch
            {
                "daily" => _pdfService.GenerateDailyReportPdf((DailyReportDto)report),
                // TODO: Добавить генераторы для других типов отчётов
                _ => throw new NotImplementedException($"PDF для {request.ReportType} не реализован")
            };

            return File(pdfBytes, "application/pdf", 
                $"Report_{request.ReportType}_{request.DateFrom:yyyyMMdd}.pdf");
        }
        catch (ArgumentException ex)
        {
            return BadRequest(new { error = "Некорректные параметры отчёта", message = ex.Message });
        }
        catch (Exception ex)
        {
            return StatusCode(500, new { error = "Ошибка генерации PDF", message = ex.Message });
        }
    }
}