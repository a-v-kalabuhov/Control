using ClosedXML.Excel;
using FluentAssertions;
using Control.Core.DTOs.Planning;
using Control.Core.DTOs.Report;
using Control.Core.Entities;
using Control.Core.Enums;
using Control.Core.Policies;
using Control.Infrastructure.Reports;
using Xunit;

namespace Control.Tests.Unit.Reports;

/// <summary>Потребность в сырье (BL-54): столбцы смен, сборка и выгрузки.</summary>
public class MaterialDemandTests
{
    private static readonly DateOnly D = new(2026, 12, 28);
    private static readonly TimeZoneInfo Moscow = TimeZoneInfo.FindSystemTimeZoneById("Europe/Moscow");
    private static readonly Guid Plastic = Guid.NewGuid();
    private static readonly Guid Colorant = Guid.NewGuid();

    private static readonly Dictionary<Guid, MaterialInfo> Materials = new()
    {
        [Plastic] = new(Plastic, "ПП Бален", "PP-1", MaterialType.Plastic, true),
        [Colorant] = new(Colorant, "Красный", "C-1", MaterialType.Colorant, false)
    };

    private static readonly RecipeRow[] Recipe =
    {
        new(Colorant, MaterialType.Colorant, true, 2m), new(Plastic, MaterialType.Plastic, true, 100m)
    };

    private static DateTime Utc(int day, int hour, int minute = 0) =>
        new DateTime(2026, 12, 28, 0, 0, 0, DateTimeKind.Utc).AddDays(day).AddHours(hour).AddMinutes(minute);

    // Московские смены 08–20 и 20–08: 05:00–17:00Z и 17:00–05:00Z.
    private static List<Shift> Schedule(int firstDurationMinutes = 720) => new()
    {
        new Shift { StartMinutes = 480, DurationMinutes = firstDurationMinutes, TimeZoneId = "Europe/Moscow" },
        new Shift { StartMinutes = 1200, DurationMinutes = 720, TimeZoneId = "Europe/Moscow" }
    };

    private static IReadOnlyList<DemandShift> Shifts(int days = 2, List<Shift>? schedule = null,
        params ShiftPlanDay[] saved) =>
        MaterialDemandPeriod.Shifts(D, D.AddDays(days - 1), saved, schedule ?? Schedule(), Moscow);

    // 4 гнезда, цикл 60 с, деталь 98 г, литник 8 г → 24 кг пластика в час.
    private static DemandTask Task(DateTime start, int quantity, RecipeRow[]? recipe = null, string imm = "ТПА-1",
        double? cycle = 60, bool overdue = false) =>
        new(Guid.NewGuid(), new Guid(imm.PadRight(32, '0').Select(c => (byte)c).Take(16).ToArray()), imm, "Крышка",
            recipe ?? Recipe, new FutureRelease(start, quantity, 4, cycle), 98m, 8m, overdue);

    private static MaterialDemandDto Build(DateTime now, params DemandTask[] tasks) =>
        MaterialDemandBuilder.Build(D, D.AddDays(1), now, Shifts(), tasks, Materials);

    [Fact]
    public void Shifts_CoverPeriodWithoutGaps()
    {
        var shifts = Shifts(schedule: Schedule(firstDurationMinutes: 480));

        shifts.Select(s => (s.ShiftDate, s.Number)).Should()
            .Equal((D, 1), (D, 2), (D.AddDays(1), 1), (D.AddDays(1), 2));
        shifts[0].EndUtc.Should().Be(Utc(0, 13));
        shifts[0].UntilUtc.Should().Be(Utc(0, 17), "разрыв до следующей смены относится к предыдущей");
        shifts[^1].UntilUtc.Should().Be(Utc(2, 5));
    }

    [Fact]
    public void Shifts_SavedDayReplacesSchedule_OverlapNotCountedTwice()
    {
        var saved = new ShiftPlanDay
        {
            ShiftDate = D,
            Items =
            {
                new ShiftPlanItem { Position = 1, StartAtUtc = Utc(0, 6), EndAtUtc = Utc(1, 8), TimeZoneId = "Europe/Moscow" }
            }
        };

        var shifts = Shifts(saved: saved);

        shifts.Should().HaveCount(3);
        shifts[0].StartUtc.Should().Be(Utc(0, 6));
        shifts[0].UntilUtc.Should().Be(Utc(1, 5));
    }

    [Fact]
    public void Shifts_NoSchedule_FactoryDays()
    {
        var shifts = Shifts(schedule: new List<Shift>());

        shifts.Should().HaveCount(2).And.OnlyContain(s => s.Number == null);
        shifts[0].StartUtc.Should().Be(Utc(-1, 21));
        shifts[1].UntilUtc.Should().Be(Utc(1, 21));
    }

    [Fact]
    public void Build_SplitsReleaseByShifts_AndSumsTotals()
    {
        // 16:00–18:00Z: час в дневной смене и час в ночной.
        var demand = Build(Utc(0, 4), Task(Utc(0, 16), 480));

        demand.Columns.Should().HaveCount(4).And.OnlyContain(c => !c.IsCurrent);
        demand.Groups.Select(g => g.Type).Should().Equal(MaterialGroupTypes.Plastic, MaterialGroupTypes.Colorant);
        var plastic = demand.Groups[0].Materials.Single();
        plastic.Grams.Should().Equal(24000, 24000, 0, 0);
        plastic.TotalGrams.Should().Be(48000);
        demand.Groups[1].Materials.Single().Grams.Should().Equal(480, 480, 0, 0);
        demand.Warnings.Should().BeEmpty();
    }

    [Fact]
    public void Build_DropsPastShifts_CurrentIsMarked()
    {
        var demand = Build(Utc(0, 18), Task(Utc(0, 18), 240));

        demand.Columns.Should().HaveCount(3);
        demand.Columns.Select(c => c.IsCurrent).Should().Equal(true, false, false);
        demand.Groups[0].Total.Grams.Should().Equal(24000, 0, 0);
    }

    [Fact]
    public void Build_WholePeriodInPast_Empty()
    {
        var demand = Build(Utc(5, 0), Task(Utc(5, 0), 240));

        demand.Columns.Should().BeEmpty();
        demand.Groups.Should().BeEmpty();
        demand.Warnings.Should().BeEmpty();
    }

    [Fact]
    public void Build_ByImm_SumsToOverall()
    {
        var demand = Build(Utc(0, 4), Task(Utc(0, 6), 240, imm: "ТПА-2"), Task(Utc(0, 6), 480, imm: "ТПА-1"),
            Task(Utc(1, 6), 240, imm: "ТПА-1"));

        demand.Imms.Select(i => i.ImmName).Should().Equal("ТПА-1", "ТПА-2");
        demand.Imms[0].Groups[0].Materials.Single().Grams.Should().Equal(48000, 0, 24000, 0);
        demand.Imms.Sum(i => i.Groups[0].Total.TotalGrams).Should().Be(demand.Groups[0].Total.TotalGrams);
    }

    [Fact]
    public void Build_Warnings_OnlyForTasksInPeriod_MassWithoutRecipeIsKept()
    {
        var noRecipe = Task(Utc(0, 6), 240, Array.Empty<RecipeRow>(), cycle: null, overdue: true);
        var later = Task(Utc(9, 6), 240, Array.Empty<RecipeRow>());

        var demand = Build(Utc(0, 4), noRecipe, later);

        demand.Warnings.Should().OnlyContain(w => w.TaskId == noRecipe.TaskId);
        demand.Warnings.Select(w => w.Kind).Should().BeEquivalentTo(MaterialReportWarningKinds.NoRecipe,
            MaterialDemandWarningKinds.UnknownCycle, MaterialDemandWarningKinds.OverdueNotIssued);
        var group = demand.Groups.Single();
        group.Type.Should().Be(MaterialGroupTypes.Unspecified);
        group.Materials.Single().Grams.Should().Equal(24000, 0, 0, 0);
    }

    [Fact]
    public void Excel_ThreeSheets_DatesSumShifts_EmptyWhenNoDemand()
    {
        var demand = Build(Utc(0, 4), Task(Utc(0, 16), 480));

        using var workbook = new XLWorkbook(new MemoryStream(MaterialDemandExcel.Write(demand)));

        workbook.Worksheets.Select(s => s.Name).Should().Equal("По датам", "По сменам", "По ТПА");
        var dates = workbook.Worksheet("По датам");
        dates.Cell(5, 1).GetString().Should().Be("ПП Бален");
        dates.Cell(5, 3).GetDouble().Should().Be(48);
        dates.Cell(5, 4).GetDouble().Should().Be(48);
        dates.Cell(5, 5).IsEmpty().Should().BeTrue();
        dates.Cell(6, 1).GetString().Should().Be("Итого: Пластики");
        dates.Cell(7, 1).GetString().Should().Be("Красный (архив)");
        var shifts = workbook.Worksheet("По сменам");
        shifts.Cell(4, 5).GetString().Should().Contain("Смена 2").And.Contain("20:00–08:00");
        shifts.Cell(5, 5).GetDouble().Should().Be(24);
        var imms = workbook.Worksheet("По ТПА");
        imms.Cell(5, 1).GetString().Should().Be("ТПА-1");
        imms.Cell(5, 5).GetDouble().Should().Be(24);
        imms.Cell(7, 1).GetString().Should().Be("Все ТПА");
    }

    [Fact]
    public void Excel_CurrentShift_MarkedWithFactoryTime()
    {
        var demand = Build(Utc(0, 16), Task(Utc(0, 16), 480));

        using var workbook = new XLWorkbook(new MemoryStream(MaterialDemandExcel.Write(demand)));

        workbook.Worksheet("По датам").Cell(4, 4).GetString().Should().Be("28.12.2026\n(с\u00a019:00)");
        workbook.Worksheet("По датам").Cell(4, 5).GetString().Should().Be("29.12.2026");
        workbook.Worksheet("По сменам").Cell(4, 4).GetString().Should().EndWith("(с\u00a019:00)");
    }

    [Fact]
    public void Pdf_BlocksPerShift_ThenTotals()
    {
        var demand = Build(Utc(0, 16), Task(Utc(0, 16), 480), Task(Utc(0, 16), 4, Array.Empty<RecipeRow>()));

        var blocks = MaterialDemandPdf.Blocks(demand);

        blocks.Should().HaveCount(5);
        blocks[0].Should().Match<MaterialDemandPdf.Block>(b =>
            b.Date == "28.12.2026" && b.Shift == "Смена 1" && b.Time == "08:00–20:00 (с\u00a019:00)");
        blocks[0].Lines.Select(l => (l.Material, l.Kg)).Should().Equal(
            ("ПП Бален", "24,0"), ("Красный (архив)", "0,5"), ("Материал не указан", "0,4"));
        blocks[2].Lines.Should().BeEmpty();
        blocks[^1].Lines.Select(l => l.Material).Should().Equal("ПП Бален", "Итого: Пластики", "Красный (архив)",
            "Итого: Красители", "Материал не указан");
        MaterialDemandPdf.Render(demand).Take(4).Should().Equal("%PDF"u8.ToArray());
    }
}
