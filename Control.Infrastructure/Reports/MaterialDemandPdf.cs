using System.Globalization;
using QuestPDF.Fluent;
using QuestPDF.Helpers;
using QuestPDF.Infrastructure;
using Control.Core.DTOs.Planning;
using Control.Core.DTOs.Report;

namespace Control.Infrastructure.Reports;

/// <summary>
/// Печатная форма потребности в сырье (BL-54): дата, номер и время смены, материалы с количеством,
/// в конце — итоги за период.
/// </summary>
public static class MaterialDemandPdf
{
    private static readonly NumberFormatInfo Numbers = new()
        { NumberGroupSeparator = "\u00a0", NumberDecimalSeparator = "," };

    /// <summary>Блок таблицы: заголовочные ячейки слева и строки материалов справа.</summary>
    internal sealed record Block(string Date, string Shift, string Time, IReadOnlyList<Line> Lines);

    internal sealed record Line(string Material, string? Article, string Kg, bool IsTotal = false);

    internal static IReadOnlyList<Block> Blocks(MaterialDemandDto demand)
    {
        var blocks = demand.Columns.Select((column, index) => new Block(
            MaterialDemandText.Date(column.ShiftDate),
            MaterialDemandText.Shift(column),
            MaterialDemandText.Time(column) + (column.IsCurrent ? " " + MaterialDemandText.Since(demand, column) : string.Empty),
            demand.Groups.SelectMany(g => g.Materials)
                .Where(m => m.Grams[index] != 0m)
                .Select(m => MaterialLine(m, m.Grams[index]))
                .ToList())).ToList();

        blocks.Add(new Block("Итого за период", string.Empty, string.Empty, demand.Groups
            .SelectMany(g =>
            {
                var lines = g.Materials.Select(m => MaterialLine(m, m.TotalGrams));
                return g.Type == MaterialGroupTypes.Unspecified
                    ? lines
                    : lines.Append(new Line(MaterialDemandText.GroupTotal(g.Type), null, Kg(g.Total.TotalGrams), true));
            })
            .ToList()));
        return blocks;
    }

    public static byte[] Render(MaterialDemandDto demand)
    {
        QuestPDF.Settings.License = LicenseType.Community;
        return Document.Create(container => container.Page(page =>
        {
            page.Size(PageSizes.A4);
            page.Margin(12, Unit.Millimetre);
            page.DefaultTextStyle(style => style.FontSize(9));

            page.Header().Column(header =>
            {
                header.Item().Text(MaterialDemandText.Title(demand)).SemiBold().FontSize(14);
                header.Item().Text(MaterialDemandText.GeneratedAt(demand));
            });

            page.Content().PaddingVertical(6).Column(content =>
            {
                content.Item().Table(table => BuildTable(table, Blocks(demand)));
                if (demand.Warnings.Count > 0)
                {
                    content.Item().PaddingTop(8).Text("Предупреждения").SemiBold();
                    foreach (var warning in demand.Warnings)
                        content.Item().Text($"{warning.ImmName}, {warning.ProductFullArticle}: "
                                            + MaterialDemandText.Warning(warning.Kind));
                }
                content.Item().PaddingTop(8).Text(MaterialDemandText.Footnote).FontColor(Colors.Grey.Darken1);
            });

            page.Footer().AlignCenter().Text(text =>
            {
                text.Span("Страница ");
                text.CurrentPageNumber();
                text.Span(" из ");
                text.TotalPages();
            });
        })).GeneratePdf();
    }

    private static void BuildTable(TableDescriptor table, IReadOnlyList<Block> blocks)
    {
        table.ColumnsDefinition(columns =>
        {
            columns.RelativeColumn(1.4f);
            columns.RelativeColumn(1.1f);
            columns.RelativeColumn(1.6f);
            columns.RelativeColumn(4f);
            columns.RelativeColumn(2f);
            columns.RelativeColumn(1.5f);
        });
        table.Header(header =>
        {
            foreach (var title in new[] { "Дата", "Смена", "Время", "Материал", "Артикул", "Количество, кг" })
                header.Cell().Background(Colors.Grey.Lighten3).Element(Cell).Text(title).SemiBold();
        });

        // Дата и смена повторяются в каждой строке: объединённая ячейка не переносится между страницами.
        foreach (var block in blocks)
        {
            var lines = block.Lines.Count > 0 ? block.Lines : new[] { new Line("Потребности нет", null, "—") };
            foreach (var line in lines)
            {
                if (block.Shift.Length == 0)
                {
                    table.Cell().ColumnSpan(3).Element(Cell).Text(block.Date).SemiBold();
                }
                else
                {
                    table.Cell().Element(Cell).Text(block.Date);
                    table.Cell().Element(Cell).Text(block.Shift);
                    table.Cell().Element(Cell).Text(block.Time);
                }
                Write(table.Cell().Element(Cell), line.Material, line.IsTotal);
                Write(table.Cell().Element(Cell), line.Article ?? string.Empty, line.IsTotal);
                Write(table.Cell().Element(Cell).AlignRight(), line.Kg, line.IsTotal);
            }
        }
    }

    private static void Write(IContainer cell, string value, bool bold)
    {
        var text = cell.Text(value);
        if (bold) text.SemiBold();
    }

    private static IContainer Cell(IContainer container) =>
        container.Border(0.5f).BorderColor(Colors.Grey.Medium).Padding(3);

    private static Line MaterialLine(MaterialDemandRowDto material, decimal grams) =>
        new(MaterialConsumptionExcel.Label(material.Name, null, material.IsActive), material.Article, Kg(grams));

    private static string Kg(decimal grams) => (grams / 1000m).ToString("#,##0.0", Numbers);
}
