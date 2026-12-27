using ClosedXML.Excel;
using Control.Core.DTOs.Report;
using Control.Infrastructure.Reports;
using FluentAssertions;

namespace Control.Tests.Unit.Reports;

public class MaterialConsumptionExcelTests
{
    private const string Footnote = "Расход при наладке и при работе без задания не учитывается";

    // ── Лист «Расход» ──

    [Fact]
    public void Write_ReturnsTwoSheets()
    {
        using var book = Open(Report());

        book.Worksheets.Select(w => w.Name).Should().Equal("Расход", "Отклонение от нормы");
    }

    [Fact]
    public void Consumption_HeaderAndNumericCells()
    {
        using var book = Open(Report());
        var sheet = book.Worksheet("Расход");
        var header = RowOf(sheet, "Материал");

        Texts(sheet, header, 7).Should().Equal("Материал", "Тип", "План, кг", "Факт, кг",
            "в т. ч. предварительно, кг", "Отклонение, кг", "Отклонение, %");

        var row = RowOf(sheet, "ПП Бален");
        sheet.Cell(row, 2).GetString().Should().Be("Пластик");
        sheet.Cell(row, 3).DataType.Should().Be(XLDataType.Number);
        sheet.Cell(row, 3).GetDouble().Should().Be(1000);
        sheet.Cell(row, 4).DataType.Should().Be(XLDataType.Number);
        sheet.Cell(row, 4).GetDouble().Should().Be(760.2);
        sheet.Cell(row, 4).Style.NumberFormat.Format.Should().Be("#,##0.0");
        sheet.Cell(row, 5).GetString().Should().Be("—");
        sheet.Cell(row, 6).GetDouble().Should().Be(-239.8);
        sheet.Cell(row, 7).GetDouble().Should().BeApproximately(-0.2398, 0.00001);
        sheet.Cell(row, 7).Style.NumberFormat.Format.Should().Be("0.0%");
    }

    [Fact]
    public void Consumption_KilogramsAreNotRounded()
    {
        var report = Report();
        report.Groups[0].Materials[0].FactGrams = 760_234.5m;
        report.Groups[0].Materials[0].PreliminaryGrams = 1_234m;

        using var book = Open(report);
        var sheet = book.Worksheet("Расход");
        var row = RowOf(sheet, "ПП Бален");

        sheet.Cell(row, 4).GetDouble().Should().Be(760.2345);
        sheet.Cell(row, 5).GetDouble().Should().Be(1.234);
    }

    [Fact]
    public void Consumption_TotalsArchiveAndNullPercent()
    {
        var report = Report();
        report.Groups[0].Materials[0].IsActive = false;
        report.Groups.Add(new MaterialConsumptionGroupDto
        {
            Type = MaterialGroupTypes.Unspecified,
            Materials = { new MaterialConsumptionRowDto { Name = "Материал не указан", IsActive = true, FactGrams = 400 } }
        });

        using var book = Open(report);
        var sheet = book.Worksheet("Расход");

        sheet.Cell(RowOf(sheet, "ПП Бален (архив)"), 3).GetDouble().Should().Be(1000);
        sheet.Cell(RowOf(sheet, "Итого: Пластики"), 3).GetDouble().Should().Be(1000);
        var unspecified = RowOf(sheet, "Материал не указан");
        sheet.Cell(unspecified, 7).GetString().Should().Be("—");
        Column(sheet).Should().NotContain("Итого: Материал не указан");
    }

    [Fact]
    public void Consumption_SameNames_DistinguishedByArticle()
    {
        var report = Report();
        report.Groups[0].Materials.Add(new MaterialConsumptionRowDto
        {
            MaterialId = Guid.NewGuid(), Name = "ПП Бален", Article = "PP-2", IsActive = true
        });

        using var book = Open(report);

        Column(book.Worksheet("Расход")).Should().Contain("ПП Бален, PP-1").And.Contain("ПП Бален, PP-2");
    }

    [Fact]
    public void Consumption_WarningsBlockAndFootnote()
    {
        var report = Report();
        report.Warnings.Add(Warning(MaterialReportWarningKinds.NoRecipe));
        report.Warnings.Add(Warning(MaterialReportWarningKinds.PlasticSumBelow100));
        report.Warnings.Add(Warning(MaterialReportWarningKinds.PlasticSumAbove100));
        var mismatch = Warning(MaterialReportWarningKinds.ClosedOutputMismatch);
        mismatch.ShiftDate = new DateOnly(2026, 12, 1);
        mismatch.ShiftNumber = 1;
        mismatch.ReportQuantity = 8;
        mismatch.CyclesQuantity = 4;
        report.Warnings.Add(mismatch);

        using var book = Open(report);
        var sheet = book.Worksheet("Расход");
        var title = RowOf(sheet, "Предупреждения");

        title.Should().BeGreaterThan(RowOf(sheet, "Итого: Пластики"));
        Enumerable.Range(title + 1, 4).Select(r => sheet.Cell(r, 1).GetString())
            .Should().AllBe("ТПА-3, Крышка 12.0");
        Enumerable.Range(title + 1, 4).Select(r => sheet.Cell(r, 2).GetString()).Should().Equal(
            "Нет рецепта: масса отнесена к строке «Материал не указан»",
            "Сумма пластиков меньше 100 %: остаток отнесён к строке «Материал не указан»",
            "Сумма пластиков больше 100 %: доли уменьшены до 100 %",
            "Смена 01.12.2026 № 1: привязка циклов изменилась после закрытия. "
            + "В рапорте 8 шт, по циклам 4 шт. В отчёте число из рапорта");
        sheet.LastRowUsed()!.Cell(1).GetString().Should().Be(Footnote);
    }

    [Fact]
    public void Consumption_NoWarnings_NoBlock()
    {
        using var book = Open(Report());
        var sheet = book.Worksheet("Расход");

        Column(sheet).Should().NotContain("Предупреждения");
        sheet.LastRowUsed()!.Cell(1).GetString().Should().Be(Footnote);
    }

    // ── Лист «Отклонение от нормы» ──

    [Fact]
    public void Deviation_OneRowPerTask()
    {
        using var book = Open(Report());
        var sheet = book.Worksheet("Отклонение от нормы");
        var header = RowOf(sheet, "Материал");

        RowOf(sheet, "По закрытым сменам. Не закрыто смен за период: 3").Should().BeLessThan(header);
        Texts(sheet, header, 10).Should().Equal("Материал", "Изделие", "Задание", "План, шт", "Факт, шт",
            "Норма, г/дет.", "Факт, г/дет.", "Перерасход, кг", "%", "Примечание");

        sheet.LastRowUsed()!.RowNumber().Should().Be(header + 1);
        var row = header + 1;
        Texts(sheet, row, 3).Should().Equal("ПП Бален", "Крышка 12.0", "ТПА-3, 01.12–03.12");
        sheet.Cell(row, 4).GetDouble().Should().Be(10_000);
        sheet.Cell(row, 5).GetDouble().Should().Be(7_000);
        sheet.Cell(row, 6).GetDouble().Should().Be(100);
        sheet.Cell(row, 7).GetDouble().Should().Be(108.6);
        sheet.Cell(row, 8).GetDouble().Should().Be(60.2);
        sheet.Cell(row, 8).Style.NumberFormat.Format.Should().Be("#,##0.0");
        sheet.Cell(row, 9).GetDouble().Should().BeApproximately(0.086, 0.00001);
        sheet.Cell(row, 9).Style.NumberFormat.Format.Should().Be("0.0%");
        sheet.Cell(row, 10).GetString().Should().BeEmpty();
    }

    [Fact]
    public void Deviation_ManualOutputNote_SingleReleaseDate_NullPercent()
    {
        var report = Report();
        var task = report.Deviations[0].Products[0].Tasks[0];
        task.HasManualOutput = true;
        task.AutomaticQuantity = 6_500;
        task.ReleaseTo = task.ReleaseFrom;
        task.OverrunPercent = null;

        using var book = Open(report);
        var sheet = book.Worksheet("Отклонение от нормы");
        var row = RowOf(sheet, "Материал") + 1;

        sheet.Cell(row, 3).GetString().Should().Be("ТПА-3, 01.12");
        sheet.Cell(row, 9).GetString().Should().Be("—");
        sheet.Cell(row, 10).GetString().Should().Be("Ручной выпуск: 7 000 шт, автоматический: 6 500 шт");
    }

    [Fact]
    public void Deviation_Empty_SingleDashRow()
    {
        var report = Report();
        report.Deviations.Clear();

        using var book = Open(report);
        var sheet = book.Worksheet("Отклонение от нормы");
        var header = RowOf(sheet, "Материал");

        sheet.LastRowUsed()!.RowNumber().Should().Be(header + 1);
        Texts(sheet, header + 1, 10).Should().AllBe("—");
    }

    [Fact]
    public void Deviation_SameNameOnlyInGroups_StillDistinguishedByArticle()
    {
        var report = Report();
        report.Groups[0].Materials.Add(new MaterialConsumptionRowDto
        {
            MaterialId = Guid.NewGuid(), Name = "ПП Бален", Article = "PP-2", IsActive = true
        });

        using var book = Open(report);
        var sheet = book.Worksheet("Отклонение от нормы");

        sheet.Cell(RowOf(sheet, "Материал") + 1, 1).GetString().Should().Be("ПП Бален, PP-1");
    }

    // ── Помощники ──

    private static XLWorkbook Open(MaterialConsumptionReportDto report) =>
        new(new MemoryStream(MaterialConsumptionExcel.Write(report)));

    private static IEnumerable<string> Column(IXLWorksheet sheet) =>
        sheet.Column(1).CellsUsed().Select(c => c.GetString());

    private static int RowOf(IXLWorksheet sheet, string first) =>
        sheet.Column(1).CellsUsed().Single(c => c.GetString() == first).Address.RowNumber;

    private static IEnumerable<string> Texts(IXLWorksheet sheet, int row, int count) =>
        Enumerable.Range(1, count).Select(c => sheet.Cell(row, c).GetString()).ToList();

    private static MaterialReportWarningDto Warning(string kind) => new()
    {
        Kind = kind, TaskId = Guid.NewGuid(), ImmName = "ТПА-3", ProductFullArticle = "Крышка 12.0"
    };

    /// <summary>Контрольный пример спеки, только пластик.</summary>
    private static MaterialConsumptionReportDto Report()
    {
        var materialId = Guid.NewGuid();
        var plastic = new MaterialConsumptionRowDto
        {
            MaterialId = materialId, Name = "ПП Бален", Article = "PP-1", IsActive = true,
            PlanGrams = 1_000_000, FactGrams = 760_200, DeviationGrams = -239_800, DeviationPercent = -23.98m
        };
        var task = new TaskDeviationDto
        {
            TaskId = Guid.NewGuid(), ImmName = "ТПА-3",
            ReleaseFrom = new DateOnly(2026, 12, 1), ReleaseTo = new DateOnly(2026, 12, 3),
            PlanQuantity = 10_000, FactQuantity = 7_000, NormGramsPerPart = 100, FactGramsPerPart = 108.6m,
            OverrunGrams = 60_200, OverrunPercent = 8.6m, AutomaticQuantity = 7_000
        };
        return new MaterialConsumptionReportDto
        {
            DateFrom = new DateOnly(2026, 12, 1),
            DateTo = new DateOnly(2026, 12, 7),
            UnclosedShiftCount = 3,
            Groups =
            {
                new MaterialConsumptionGroupDto
                {
                    Type = MaterialGroupTypes.Plastic,
                    Total = new MaterialConsumptionAmountsDto
                    {
                        PlanGrams = 1_000_000, FactGrams = 760_200, DeviationGrams = -239_800,
                        DeviationPercent = -23.98m
                    },
                    Materials = { plastic }
                }
            },
            Deviations =
            {
                new MaterialDeviationDto
                {
                    MaterialId = materialId, Name = "ПП Бален", Article = "PP-1", IsActive = true,
                    OverrunGrams = 60_200, OverrunPercent = 8.6m,
                    Products =
                    {
                        new ProductDeviationDto
                        {
                            ProductId = Guid.NewGuid(), ProductFullArticle = "Крышка 12.0", Tasks = { task }
                        }
                    }
                }
            }
        };
    }
}
