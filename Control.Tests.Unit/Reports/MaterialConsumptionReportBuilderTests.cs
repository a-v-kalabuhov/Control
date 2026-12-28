using Control.Core.DTOs.Report;
using Control.Core.Enums;
using Control.Core.Policies;
using Control.Infrastructure.Reports;
using FluentAssertions;

namespace Control.Tests.Unit.Reports;

public class MaterialConsumptionReportBuilderTests
{
    private static readonly DateOnly From = new(2026, 12, 1);
    private static readonly DateOnly To = new(2026, 12, 7);

    private static readonly MaterialInfo Plastic = new(Guid.NewGuid(), "ПП Бален", "PP-1", MaterialType.Plastic, true);
    private static readonly MaterialInfo Colorant = new(Guid.NewGuid(), "Краситель красный", "C-1", MaterialType.Colorant, true);

    private static RecipeRow Row(MaterialInfo m, decimal percent) => new(m.Id, m.Type, m.IsActive, percent);

    private static ClosedTaskShift Shift(int day, long quantity, decimal fact = 0, decimal norm = 0,
        bool manual = false, int? automatic = null, int? cycles = null, int number = 1)
    {
        var auto = automatic ?? (int)quantity;
        return new ClosedTaskShift(new DateOnly(2026, 12, day), number,
            new ClosedShiftOutput(quantity, auto, manual, fact, norm), cycles ?? auto);
    }

    private static MaterialReportTask Task(IReadOnlyList<RecipeRow>? recipe = null,
        TaskPlanAmount? plan = null, long closedPlan = 0, long preliminaryQuantity = 0, decimal preliminaryGrams = 0,
        ClosedTaskShift[]? shifts = null, Guid? productId = null, string product = "Крышка 12.0", string imm = "ТПА-3") =>
        new(Guid.NewGuid(), imm, productId ?? Guid.NewGuid(), product, recipe ?? [Row(Plastic, 100)],
            plan ?? new TaskPlanAmount(0, 0), closedPlan, preliminaryQuantity, preliminaryGrams, shifts ?? []);

    private static MaterialConsumptionReportDto Build(IEnumerable<MaterialReportTask> tasks, params MaterialInfo[] extra) =>
        MaterialConsumptionReportBuilder.Build(From, To, 0, tasks.ToList(),
            new[] { Plastic, Colorant }.Concat(extra).ToDictionary(m => m.Id));

    private static MaterialConsumptionRowDto RowOf(MaterialConsumptionReportDto report, MaterialInfo material) =>
        report.Groups.SelectMany(g => g.Materials).Single(r => r.MaterialId == material.Id);

    [Fact]
    public void ControlExample_MatchesSpec()
    {
        var task = Task([Row(Plastic, 100), Row(Colorant, 2)], new TaskPlanAmount(10_000, 1_000_000), 10_000,
            shifts: [Shift(1, 7000, 760_200, 700_000)]);

        var report = MaterialConsumptionReportBuilder.Build(From, To, 3, [task],
            new[] { Plastic, Colorant }.ToDictionary(m => m.Id));

        report.DateFrom.Should().Be(From);
        report.DateTo.Should().Be(To);
        report.UnclosedShiftCount.Should().Be(3);
        report.Warnings.Should().BeEmpty();

        var plastic = RowOf(report, Plastic);
        plastic.PlanGrams.Should().Be(1_000_000m);
        plastic.FactGrams.Should().Be(760_200m);
        plastic.DeviationGrams.Should().Be(-239_800m);
        plastic.DeviationPercent.Should().BeApproximately(-23.98m, 0.001m);
        var colorant = RowOf(report, Colorant);
        colorant.PlanGrams.Should().Be(20_000m);
        colorant.FactGrams.Should().Be(15_204m);

        var plasticTree = report.Deviations.Single(d => d.MaterialId == Plastic.Id);
        plasticTree.OverrunGrams.Should().Be(60_200m);
        plasticTree.OverrunPercent.Should().Be(8.6m);
        report.Deviations.Single(d => d.MaterialId == Colorant.Id).OverrunGrams.Should().Be(1_204m);

        var product = plasticTree.Products.Single();
        product.NormGramsPerPart.Should().Be(100m);
        product.FactGramsPerPart.Should().Be(108.6m);
        product.PlanQuantity.Should().Be(10_000);
        product.FactQuantity.Should().Be(7_000);
    }

    [Fact]
    public void Preliminary_IsInFact_ButNotInDeviations()
    {
        var report = Build([Task(preliminaryQuantity: 4, preliminaryGrams: 400)]);

        var row = RowOf(report, Plastic);
        row.FactGrams.Should().Be(400m);
        row.PreliminaryGrams.Should().Be(400m);
        report.Deviations.Should().BeEmpty();
    }

    [Fact]
    public void Groups_OrderedAndSubtotaled()
    {
        var abs = new MaterialInfo(Guid.NewGuid(), "АБС", "ABS-1", MaterialType.Plastic, false);
        var report = Build(
        [
            Task([Row(Plastic, 50), Row(Colorant, 2)], new TaskPlanAmount(10, 1000), preliminaryQuantity: 10, preliminaryGrams: 1200),
            Task([Row(abs, 100)], new TaskPlanAmount(10, 500), preliminaryQuantity: 10, preliminaryGrams: 300)
        ], abs);

        report.Groups.Select(g => g.Type).Should().Equal("plastic", "colorant", "unspecified");
        var plastics = report.Groups[0];
        plastics.Materials.Select(m => m.Name).Should().Equal("АБС", "ПП Бален");
        plastics.Materials[0].IsActive.Should().BeFalse();
        plastics.Total.PlanGrams.Should().Be(1000m);
        plastics.Total.FactGrams.Should().Be(900m);
        plastics.Total.PreliminaryGrams.Should().Be(900m);
        plastics.Total.DeviationGrams.Should().Be(-100m);
        plastics.Total.DeviationPercent.Should().Be(-10m);
        var unspecified = report.Groups[2].Materials.Single();
        unspecified.MaterialId.Should().BeNull();
        unspecified.Name.Should().Be("Материал не указан");
        unspecified.Article.Should().BeNull();
        unspecified.IsActive.Should().BeTrue();
        unspecified.PlanGrams.Should().Be(500m);
    }

    [Fact]
    public void SameNameMaterials_AreSeparateRows()
    {
        var other = Plastic with { Id = Guid.NewGuid(), Article = "PP-2" };
        var report = Build(
        [
            Task(plan: new TaskPlanAmount(1, 100)),
            Task([Row(other, 100)], new TaskPlanAmount(1, 200))
        ], other);

        report.Groups.Single().Materials.Select(m => m.Article).Should().Equal("PP-1", "PP-2");
    }

    [Fact]
    public void ZeroPlan_PercentIsNull()
    {
        var report = Build([Task(preliminaryQuantity: 4, preliminaryGrams: 400)]);

        RowOf(report, Plastic).DeviationPercent.Should().BeNull();
        report.Groups.Single().Total.DeviationPercent.Should().BeNull();
    }

    [Fact]
    public void ZeroWeights_PercentIsNull()
    {
        var report = Build([Task(shifts: [Shift(1, 10)])]);

        RowOf(report, Plastic).DeviationPercent.Should().BeNull();
        var material = report.Deviations.Single();
        material.OverrunPercent.Should().BeNull();
        material.Products.Single().OverrunPercent.Should().BeNull();
        material.Products.Single().Tasks.Single().OverrunPercent.Should().BeNull();
    }

    [Fact]
    public void Tree_SortedByOverrunGramsDescending()
    {
        var abs = new MaterialInfo(Guid.NewGuid(), "АБС", "ABS-1", MaterialType.Plastic, true);
        var productId = Guid.NewGuid();
        var report = Build(
        [
            Task([Row(abs, 100)], shifts: [Shift(1, 10, 1010, 1000)]),
            Task(shifts: [Shift(1, 10, 1020, 1000)], productId: productId, product: "Б", imm: "ТПА-1"),
            Task(shifts: [Shift(1, 10, 1300, 1000)], productId: productId, product: "Б", imm: "ТПА-2"),
            Task(shifts: [Shift(1, 10, 1500, 1000)], product: "В"),
            Task(shifts: [Shift(1, 10, 900, 1000)], product: "А")
        ], abs);

        report.Deviations.Select(d => d.Name).Should().Equal("ПП Бален", "АБС");
        var products = report.Deviations[0].Products;
        products.Select(p => p.ProductFullArticle).Should().Equal("В", "Б", "А");
        products[1].Tasks.Select(t => t.ImmName).Should().Equal("ТПА-2", "ТПА-1");
    }

    [Fact]
    public void Product_AggregatesTasks()
    {
        var productId = Guid.NewGuid();
        var report = Build(
        [
            Task(closedPlan: 200, shifts: [Shift(1, 100, 11_000, 10_000)], productId: productId),
            Task(closedPlan: 400, shifts: [Shift(2, 300, 37_000, 30_000)], productId: productId)
        ]);

        var product = report.Deviations.Single().Products.Single();
        product.ProductId.Should().Be(productId);
        product.Tasks.Should().HaveCount(2);
        product.PlanQuantity.Should().Be(600);
        product.FactQuantity.Should().Be(400);
        product.NormGramsPerPart.Should().Be(100m);
        product.FactGramsPerPart.Should().Be(120m);
        product.OverrunGrams.Should().Be(8_000m);
        product.OverrunPercent.Should().Be(20m);
    }

    [Fact]
    public void ManualMark_AutomaticQuantityIsTaskTotal()
    {
        var report = Build([Task(shifts:
        [
            Shift(1, 100, manual: true, automatic: 90),
            Shift(2, 50)
        ])]);

        var task = report.Deviations.Single().Products.Single().Tasks.Single();
        task.HasManualOutput.Should().BeTrue();
        task.FactQuantity.Should().Be(150);
        task.AutomaticQuantity.Should().Be(140);
    }

    [Fact]
    public void ReleaseDates_FromShiftsWithOutput()
    {
        var report = Build([Task(shifts: [Shift(1, 0), Shift(3, 10), Shift(2, 10), Shift(5, 0)])]);

        var task = report.Deviations.Single().Products.Single().Tasks.Single();
        task.ReleaseFrom.Should().Be(new DateOnly(2026, 12, 2));
        task.ReleaseTo.Should().Be(new DateOnly(2026, 12, 3));
    }

    [Fact]
    public void TaskWithoutPlanAndFact_Skipped()
    {
        var report = Build([Task([], shifts: [Shift(1, 0)])]);

        report.Groups.Should().BeEmpty();
        report.Deviations.Should().BeEmpty();
        report.Warnings.Should().BeEmpty();
    }

    [Fact]
    public void RecipeIssues_ProduceWarnings()
    {
        var plan = new TaskPlanAmount(1, 100);
        var none = Task([], plan, imm: "ТПА-1");
        var below = Task([Row(Plastic, 90)], plan, imm: "ТПА-2");
        var above = Task([Row(Plastic, 110)], plan, imm: "ТПА-3");

        var report = Build([none, below, above, Task(plan: plan)]);

        report.Warnings.Select(w => (w.TaskId, w.Kind)).Should().BeEquivalentTo(new[]
        {
            (none.TaskId, "noRecipe"),
            (below.TaskId, "plasticSumBelow100"),
            (above.TaskId, "plasticSumAbove100")
        });
        report.Warnings.Should().OnlyContain(w => w.ShiftDate == null && w.ShiftNumber == null
            && w.ReportQuantity == null && w.CyclesQuantity == null && w.ProductFullArticle == "Крышка 12.0");
    }

    [Fact]
    public void Mismatch_WarnsPerShift_EvenWhenReportOutputIsZero()
    {
        var task = Task(shifts: [Shift(1, 0, cycles: 4, number: 2), Shift(2, 0)]);

        var report = Build([task]);

        report.Warnings.Should().ContainSingle().Which.Should().BeEquivalentTo(new MaterialReportWarningDto
        {
            Kind = "closedOutputMismatch",
            TaskId = task.TaskId,
            ImmName = "ТПА-3",
            ProductFullArticle = "Крышка 12.0",
            ShiftDate = new DateOnly(2026, 12, 1),
            ShiftNumber = 2,
            ReportQuantity = 0,
            CyclesQuantity = 4
        });
    }

    [Fact]
    public void ZeroWeightSetupScrapOnly_IsReported_ButNotInDeviations()
    {
        var shift = new ClosedTaskShift(new DateOnly(2026, 12, 1), 1,
            new ClosedShiftOutput(0, 0, false, 0m, 0m, SetupScrapParts: 8), 0);

        var report = Build([Task(shifts: [shift])]);

        RowOf(report, Plastic).FactGrams.Should().Be(0m);
        report.Deviations.Should().BeEmpty(); // штук факта нет (BL-57)
    }
}
