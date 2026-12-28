using System.Globalization;
using ClosedXML.Excel;
using Control.Core.DTOs.Report;

namespace Control.Infrastructure.Reports;

/// <summary>
/// Выгрузка отчёта «Анализ простоев» (BL-16) в Excel. Часы пишутся без округления: округляет только
/// формат ячейки. Времена — в поясе завода.
/// </summary>
public static class DowntimeReportExcel
{
    private const string Title = "Анализ простоев";
    private const string NoReason = "Причина не указана";
    private const string NotAssigned = "Не назначен";
    private const string Running = "Идёт";
    private const string PercentFormat = "0.0%";
    private const string HoursFormat = "#,##0.00";
    private const string DateTimeFormat = "dd.MM.yyyy HH:mm";
    private const int HeaderRow = 6;

    public static byte[] Write(DowntimeReportExport export)
    {
        using var workbook = new XLWorkbook();
        WriteReasons(workbook.Worksheets.Add("По причинам"), export);
        WriteDowntimes(workbook.Worksheets.Add("Простои"), export);

        using var stream = new MemoryStream();
        workbook.SaveAs(stream);
        return stream.ToArray();
    }

    private static void WriteReasons(IXLWorksheet sheet, DowntimeReportExport export)
    {
        WriteTitle(sheet, export);
        WriteHeader(sheet, "Причина", "Часы", "Доля", "Простоев");

        var row = HeaderRow + 1;
        foreach (var reason in export.Summary.Reasons)
        {
            sheet.Cell(row, 1).Value = reason.ReasonName ?? NoReason;
            WriteHours(sheet.Cell(row, 2), reason.Seconds);
            WriteShare(sheet.Cell(row, 3), reason.Seconds, export.Summary.Seconds);
            sheet.Cell(row++, 4).Value = reason.EventCount;
        }

        sheet.Cell(row, 1).Value = "Итого";
        WriteHours(sheet.Cell(row, 2), export.Summary.Seconds);
        WriteShare(sheet.Cell(row, 3), export.Summary.Seconds, export.Summary.Seconds);
        sheet.Cell(row, 4).Value = export.Summary.EventCount;
        sheet.Row(row).Style.Font.Bold = true;

        // Ширина — по таблице: строки шапки колонки не растягивают.
        sheet.Columns(1, 4).AdjustToContents(HeaderRow, row);
    }

    private static void WriteDowntimes(IXLWorksheet sheet, DowntimeReportExport export)
    {
        WriteTitle(sheet, export);
        WriteHeader(sheet, "Причина", "ТПА", "Начало", "Конец", "В периоде (ч)", "Литейщики");

        var row = HeaderRow + 1;
        foreach (var (reason, details) in export.Summary.Reasons.Zip(export.Details))
        foreach (var imm in details.Imms)
        foreach (var downtime in imm.Events)
        {
            sheet.Cell(row, 1).Value = reason.ReasonName ?? NoReason;
            sheet.Cell(row, 2).Value = MaterialConsumptionExcel.Label(imm.ImmName, null, imm.IsActive);
            WriteTime(sheet.Cell(row, 3), downtime.StartTime, export.TimeZone);
            if (downtime.EndTime is { } end)
                WriteTime(sheet.Cell(row, 4), end, export.TimeZone);
            else
                sheet.Cell(row, 4).Value = Running;
            WriteHours(sheet.Cell(row, 5), downtime.Seconds);
            sheet.Cell(row++, 6).Value = downtime.Operators.Count == 0
                ? NotAssigned
                : string.Join(", ", downtime.Operators);
        }

        sheet.Range(HeaderRow, 1, row - 1, 6).SetAutoFilter();
        sheet.Columns(1, 6).AdjustToContents(HeaderRow, row - 1);
    }

    private static void WriteTitle(IXLWorksheet sheet, DowntimeReportExport export)
    {
        var summary = export.Summary;
        var generated = TimeZoneInfo.ConvertTimeFromUtc(summary.AsOf, export.TimeZone);
        var offset = export.TimeZone.GetUtcOffset(summary.AsOf);
        var sign = offset < TimeSpan.Zero ? "-" : "+";

        sheet.Cell(1, 1).Value = Title;
        sheet.Cell(1, 1).Style.Font.Bold = true;
        sheet.Cell(1, 1).Style.Font.FontSize = 14;
        sheet.Cell(2, 1).Value = string.Create(CultureInfo.InvariantCulture,
            $"Период: {summary.DateFrom:dd.MM.yyyy} – {summary.DateTo:dd.MM.yyyy}");
        sheet.Cell(3, 1).Value = string.Create(CultureInfo.InvariantCulture,
            $"Сформирован: {generated:dd.MM.yyyy HH:mm}");
        sheet.Cell(4, 1).Value = string.Create(CultureInfo.InvariantCulture,
            $"Время: {export.TimeZone.Id} (UTC{sign}{offset:hh\\:mm})");
        if (export.Operators is { } operators)
            sheet.Cell(5, 1).Value = $"Литейщики: {operators}";
    }

    private static void WriteHeader(IXLWorksheet sheet, params string[] titles)
    {
        for (var i = 0; i < titles.Length; i++)
        {
            sheet.Cell(HeaderRow, i + 1).Value = titles[i];
            sheet.Cell(HeaderRow, i + 1).Style.Font.Bold = true;
        }
    }

    private static void WriteHours(IXLCell cell, long seconds)
    {
        cell.Value = seconds / 3600.0;
        cell.Style.NumberFormat.Format = HoursFormat;
    }

    /// <summary>Доля от общего времени простоев отчёта.</summary>
    private static void WriteShare(IXLCell cell, long seconds, long total)
    {
        cell.Value = total == 0 ? 0 : (double)seconds / total;
        cell.Style.NumberFormat.Format = PercentFormat;
    }

    private static void WriteTime(IXLCell cell, DateTime utc, TimeZoneInfo zone)
    {
        cell.Value = TimeZoneInfo.ConvertTimeFromUtc(utc, zone);
        cell.Style.DateFormat.Format = DateTimeFormat;
    }
}
