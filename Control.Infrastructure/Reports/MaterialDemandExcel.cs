using ClosedXML.Excel;
using Control.Core.DTOs.Planning;
using Control.Core.DTOs.Report;

namespace Control.Infrastructure.Reports;

/// <summary>
/// Выгрузка потребности в сырье (BL-54) в Excel: листы «По датам», «По сменам» и «По ТПА». Массы — в кг
/// без округления; пустая ячейка — потребности нет.
/// </summary>
public static class MaterialDemandExcel
{
    private const int HeaderRow = 4;

    /// <summary>Столбец листа: заголовок и смены, которые он складывает.</summary>
    private sealed record Bucket(string Title, IReadOnlyList<int> Columns);

    public static byte[] Write(MaterialDemandDto demand)
    {
        var shifts = demand.Columns
            .Select((c, i) => new Bucket(
                $"{MaterialDemandText.Date(c.ShiftDate)}\n{MaterialDemandText.Shift(c)}\n{MaterialDemandText.Time(c)}"
                + Since(c), new[] { i }))
            .ToList();
        var dates = demand.Columns
            .Select((c, i) => (Column: c, Index: i))
            .GroupBy(x => x.Column.ShiftDate)
            .Select(g => new Bucket(MaterialDemandText.Date(g.Key) + string.Concat(g.Select(x => Since(x.Column))),
                g.Select(x => x.Index).ToList()))
            .ToList();

        string Since(MaterialDemandColumnDto column) =>
            column.IsCurrent ? "\n" + MaterialDemandText.Since(demand, column) : string.Empty;

        using var workbook = new XLWorkbook();
        WriteSheet(workbook.Worksheets.Add("По датам"), demand, dates, byImm: false);
        WriteSheet(workbook.Worksheets.Add("По сменам"), demand, shifts, byImm: false);
        WriteSheet(workbook.Worksheets.Add("По ТПА"), demand, shifts, byImm: true);

        using var stream = new MemoryStream();
        workbook.SaveAs(stream);
        return stream.ToArray();
    }

    private static void WriteSheet(IXLWorksheet sheet, MaterialDemandDto demand, IReadOnlyList<Bucket> buckets,
        bool byImm)
    {
        sheet.Cell(1, 1).Value = MaterialDemandText.Title(demand);
        sheet.Cell(1, 1).Style.Font.Bold = true;
        sheet.Cell(2, 1).Value = MaterialDemandText.GeneratedAt(demand) + ". Количество — в кг";

        var titles = (byImm ? new[] { "ТПА" } : Array.Empty<string>())
            .Concat(new[] { "Материал", "Артикул", "Итого, кг" })
            .Concat(buckets.Select(b => b.Title))
            .ToList();
        for (var i = 0; i < titles.Count; i++)
        {
            var cell = sheet.Cell(HeaderRow, i + 1);
            cell.Value = titles[i];
            cell.Style.Font.Bold = true;
            cell.Style.Alignment.WrapText = true;
            cell.Style.Alignment.Vertical = XLAlignmentVerticalValues.Top;
        }

        var row = HeaderRow + 1;
        if (byImm)
            foreach (var imm in demand.Imms)
                row = WriteGroups(sheet, row, imm.Groups, buckets, imm.ImmName, totals: false);
        row = WriteGroups(sheet, row, demand.Groups, buckets, byImm ? "Все ТПА" : null, totals: true);

        sheet.Columns(1, titles.Count).AdjustToContents(HeaderRow, row - 1);
        sheet.SheetView.Freeze(HeaderRow, byImm ? 4 : 3);

        if (demand.Warnings.Count > 0)
        {
            sheet.Cell(++row, 1).Value = "Предупреждения";
            sheet.Cell(row, 1).Style.Font.Bold = true;
            foreach (var warning in demand.Warnings)
                sheet.Cell(++row, 1).Value =
                    $"{warning.ImmName}, {warning.ProductFullArticle}: {MaterialDemandText.Warning(warning.Kind)}";
            row++;
        }
        sheet.Cell(row + 1, 1).Value = MaterialDemandText.Footnote;
    }

    private static int WriteGroups(IXLWorksheet sheet, int row, IEnumerable<MaterialDemandGroupDto> groups,
        IReadOnlyList<Bucket> buckets, string? immName, bool totals)
    {
        var offset = immName is null ? 0 : 1;
        foreach (var group in groups)
        {
            foreach (var material in group.Materials)
            {
                sheet.Cell(row, offset + 1).Value = MaterialConsumptionExcel.Label(material.Name, null, material.IsActive);
                sheet.Cell(row, offset + 2).Value = material.Article;
                WriteAmounts(material);
            }

            // У «Материал не указан» строка одна, итог повторил бы её.
            if (!totals || group.Type == MaterialGroupTypes.Unspecified) continue;
            sheet.Cell(row, offset + 1).Value = MaterialDemandText.GroupTotal(group.Type);
            sheet.Row(row).Style.Font.Bold = true;
            WriteAmounts(group.Total);
        }
        return row;

        void WriteAmounts(MaterialDemandAmountsDto amounts)
        {
            if (immName is not null)
                sheet.Cell(row, 1).Value = immName;
            MaterialConsumptionExcel.WriteKg(sheet.Cell(row, offset + 3), amounts.TotalGrams);
            for (var i = 0; i < buckets.Count; i++)
            {
                var grams = buckets[i].Columns.Sum(c => amounts.Grams[c]);
                if (grams != 0m)
                    MaterialConsumptionExcel.WriteKg(sheet.Cell(row, offset + 4 + i), grams);
            }
            row++;
        }
    }
}
