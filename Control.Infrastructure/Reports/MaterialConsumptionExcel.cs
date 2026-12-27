using System.Globalization;
using ClosedXML.Excel;
using Control.Core.DTOs.Report;

namespace Control.Infrastructure.Reports;

/// <summary>
/// Выгрузка отчёта о расходе материалов (BL-57) в Excel. Массы пишутся в кг без округления,
/// проценты — долями: округляет только формат ячейки.
/// </summary>
public static class MaterialConsumptionExcel
{
    private const string Dash = "—";
    private const string NumberFormat = "#,##0.0";
    private const string PiecesFormat = "#,##0";
    private const string PercentFormat = "0.0%";
    private const string Footnote = "Расход при наладке и при работе без задания не учитывается";

    private static readonly NumberFormatInfo Spaced = new() { NumberGroupSeparator = " " };

    public static byte[] Write(MaterialConsumptionReportDto report)
    {
        // Одноимённые материалы разных производителей различаются только артикулом. Набор общий
        // для обоих листов: каждый материал из Deviations есть и в Groups.
        var repeatedNames = report.Groups.SelectMany(g => g.Materials)
            .GroupBy(m => m.Name, StringComparer.OrdinalIgnoreCase)
            .Where(g => g.Count() > 1)
            .Select(g => g.Key)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        using var workbook = new XLWorkbook();
        WriteConsumption(workbook.Worksheets.Add("Расход"), report, repeatedNames);
        WriteDeviations(workbook.Worksheets.Add("Отклонение от нормы"), report, repeatedNames);

        using var stream = new MemoryStream();
        workbook.SaveAs(stream);
        return stream.ToArray();
    }

    // ── Расход за период ──

    private static void WriteConsumption(IXLWorksheet sheet, MaterialConsumptionReportDto report,
        IReadOnlySet<string> repeatedNames)
    {
        WritePeriod(sheet, report);
        const int headerRow = 3;
        WriteHeader(sheet, headerRow, "Материал", "Тип", "План, кг", "Факт, кг",
            "в т. ч. предварительно, кг", "Отклонение, кг", "Отклонение, %");

        var row = headerRow + 1;
        foreach (var group in report.Groups)
        {
            var (type, totalTitle) = group.Type switch
            {
                MaterialGroupTypes.Plastic => ("Пластик", "Итого: Пластики"),
                MaterialGroupTypes.Colorant => ("Краситель", "Итого: Красители"),
                _ => (Dash, (string?)null)
            };

            foreach (var material in group.Materials)
            {
                var article = repeatedNames.Contains(material.Name) ? material.Article : null;
                sheet.Cell(row, 1).Value = Label(material.Name, article, material.IsActive);
                sheet.Cell(row, 2).Value = type;
                WriteAmounts(sheet, row++, material);
            }

            // У «Материал не указан» строка одна, итог повторил бы её.
            if (totalTitle is null) continue;
            sheet.Cell(row, 1).Value = totalTitle;
            WriteAmounts(sheet, row, group.Total);
            sheet.Row(row++).Style.Font.Bold = true;
        }
        var tableEnd = row - 1;

        var lastLabelRow = tableEnd;
        if (report.Warnings.Count > 0)
        {
            row++;
            sheet.Cell(row, 1).Value = "Предупреждения";
            sheet.Cell(row++, 1).Style.Font.Bold = true;
            foreach (var warning in report.Warnings)
            {
                sheet.Cell(row, 1).Value = $"{warning.ImmName}, {warning.ProductFullArticle}";
                sheet.Cell(row++, 2).Value = WarningText(warning);
            }
            lastLabelRow = row - 1;
        }

        sheet.Cell(row + 1, 1).Value = Footnote;

        // Длинные тексты предупреждений и сноски не должны растягивать колонки таблицы.
        sheet.Column(1).AdjustToContents(headerRow, lastLabelRow);
        sheet.Columns(2, 7).AdjustToContents(headerRow, tableEnd);
    }

    private static void WriteAmounts(IXLWorksheet sheet, int row, MaterialConsumptionAmountsDto amounts)
    {
        WriteKg(sheet.Cell(row, 3), amounts.PlanGrams);
        WriteKg(sheet.Cell(row, 4), amounts.FactGrams);
        if (amounts.PreliminaryGrams == 0m)
            sheet.Cell(row, 5).Value = Dash;
        else
            WriteKg(sheet.Cell(row, 5), amounts.PreliminaryGrams);
        WriteKg(sheet.Cell(row, 6), amounts.DeviationGrams);
        WritePercent(sheet.Cell(row, 7), amounts.DeviationPercent);
    }

    // ── Отклонение от нормы ──

    private static void WriteDeviations(IXLWorksheet sheet, MaterialConsumptionReportDto report,
        IReadOnlySet<string> repeatedNames)
    {
        WritePeriod(sheet, report);
        sheet.Cell(2, 1).Value = $"По закрытым сменам. Не закрыто смен за период: {report.UnclosedShiftCount}";
        const int headerRow = 4;
        WriteHeader(sheet, headerRow, "Материал", "Изделие", "Задание", "План, шт", "Факт, шт",
            "Норма, г/дет.", "Факт, г/дет.", "Перерасход, кг", "%", "Примечание");

        var row = headerRow + 1;
        foreach (var material in report.Deviations)
        {
            var article = repeatedNames.Contains(material.Name) ? material.Article : null;
            var label = Label(material.Name, article, material.IsActive);
            foreach (var product in material.Products)
            foreach (var task in product.Tasks)
            {
                sheet.Cell(row, 1).Value = label;
                sheet.Cell(row, 2).Value = product.ProductFullArticle;
                sheet.Cell(row, 3).Value = TaskLabel(task);
                WritePieces(sheet.Cell(row, 4), task.PlanQuantity);
                WritePieces(sheet.Cell(row, 5), task.FactQuantity);
                WriteNumber(sheet.Cell(row, 6), task.NormGramsPerPart);
                WriteNumber(sheet.Cell(row, 7), task.FactGramsPerPart);
                WriteKg(sheet.Cell(row, 8), task.OverrunGrams);
                WritePercent(sheet.Cell(row, 9), task.OverrunPercent);
                if (task.HasManualOutput)
                    sheet.Cell(row, 10).Value = $"Ручной выпуск: {Pieces(task.FactQuantity)} шт, "
                                                + $"автоматический: {Pieces(task.AutomaticQuantity)} шт";
                row++;
            }
        }

        if (row == headerRow + 1)
        {
            sheet.Range(row, 1, row, 10).Value = Dash;
            row++;
        }

        sheet.Columns(1, 10).AdjustToContents(headerRow, row - 1);
    }

    private static string TaskLabel(TaskDeviationDto task)
    {
        var dates = task.ReleaseFrom == task.ReleaseTo
            ? ShortDate(task.ReleaseFrom)
            : $"{ShortDate(task.ReleaseFrom)}–{ShortDate(task.ReleaseTo)}";
        return $"{task.ImmName}, {dates}";
    }

    private static string ShortDate(DateOnly date) => date.ToString("dd.MM", CultureInfo.InvariantCulture);

    // ── Предупреждения ──

    private static string WarningText(MaterialReportWarningDto warning) => warning.Kind switch
    {
        MaterialReportWarningKinds.ClosedOutputMismatch =>
            $"Смена {warning.ShiftDate?.ToString("dd.MM.yyyy", CultureInfo.InvariantCulture)} № {warning.ShiftNumber}: "
            + $"привязка циклов изменилась после закрытия. В рапорте {Pieces(warning.ReportQuantity ?? 0)} шт, "
            + $"по циклам {Pieces(warning.CyclesQuantity ?? 0)} шт. В отчёте число из рапорта",
        _ => RecipeWarningText(warning.Kind)
    };

    internal static string RecipeWarningText(string kind) => kind switch
    {
        MaterialReportWarningKinds.NoRecipe => "Нет рецепта: масса отнесена к строке «Материал не указан»",
        MaterialReportWarningKinds.PlasticSumBelow100 =>
            "Сумма пластиков меньше 100 %: остаток отнесён к строке «Материал не указан»",
        MaterialReportWarningKinds.PlasticSumAbove100 => "Сумма пластиков больше 100 %: доли уменьшены до 100 %",
        _ => kind
    };

    // ── Общее ──

    private static void WritePeriod(IXLWorksheet sheet, MaterialConsumptionReportDto report)
    {
        sheet.Cell(1, 1).Value = string.Create(CultureInfo.InvariantCulture,
            $"Период: {report.DateFrom:dd.MM.yyyy} – {report.DateTo:dd.MM.yyyy}");
        sheet.Cell(1, 1).Style.Font.Bold = true;
    }

    private static void WriteHeader(IXLWorksheet sheet, int row, params string[] titles)
    {
        for (var i = 0; i < titles.Length; i++)
        {
            sheet.Cell(row, i + 1).Value = titles[i];
            sheet.Cell(row, i + 1).Style.Font.Bold = true;
        }
    }

    internal static string Label(string name, string? article, bool isActive) =>
        (article is null ? name : $"{name}, {article}") + (isActive ? string.Empty : " (архив)");

    private static string Pieces(long quantity) => quantity.ToString("#,##0", Spaced);

    internal static void WriteKg(IXLCell cell, decimal grams) => WriteNumber(cell, grams / 1000m);

    private static void WriteNumber(IXLCell cell, decimal value)
    {
        cell.Value = value;
        cell.Style.NumberFormat.Format = NumberFormat;
    }

    private static void WritePieces(IXLCell cell, long quantity)
    {
        cell.Value = quantity;
        cell.Style.NumberFormat.Format = PiecesFormat;
    }

    private static void WritePercent(IXLCell cell, decimal? percent)
    {
        if (percent is not { } value)
        {
            cell.Value = Dash;
            return;
        }
        cell.Value = value / 100m;
        cell.Style.NumberFormat.Format = PercentFormat;
    }
}
