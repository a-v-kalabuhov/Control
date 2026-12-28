using Control.Core.DTOs.Report;
using Control.Core.Enums;
using Control.Core.Policies;

namespace Control.Infrastructure.Reports;

/// <summary>Справочные данные материала для отчёта.</summary>
public sealed record MaterialInfo(Guid Id, string Name, string Article, MaterialType Type, bool IsActive);

/// <summary>Строка задания в закрытом сменном рапорте и выпуск по циклам в окне той же смены.</summary>
public sealed record ClosedTaskShift(DateOnly ShiftDate, int ShiftNumber, ClosedShiftOutput Output, int CyclesQuantity);

/// <summary>
/// Загруженные данные задания за период. <c>Plan</c> — план всего периода, <c>ClosedPlanQuantity</c> —
/// план только за окна закрытых смен, <c>Preliminary*</c> — факт вне закрытых рапортов.
/// </summary>
public sealed record MaterialReportTask(Guid TaskId, string ImmName, Guid ProductId, string ProductFullArticle,
    IReadOnlyList<RecipeRow> Recipe, TaskPlanAmount Plan, long ClosedPlanQuantity,
    long PreliminaryQuantity, decimal PreliminaryGrams, IReadOnlyList<ClosedTaskShift> ClosedShifts);

/// <summary>Чистая сборка отчёта о расходе материалов (BL-57) из загруженных данных.</summary>
public static class MaterialConsumptionReportBuilder
{
    internal const string UnspecifiedName = "Материал не указан";

    /// <summary>Порядок групп материалов на экране и в выгрузках.</summary>
    internal static readonly string[] GroupOrder =
        { MaterialGroupTypes.Plastic, MaterialGroupTypes.Colorant, MaterialGroupTypes.Unspecified };

    private static readonly StringComparer NameComparer = StringComparer.OrdinalIgnoreCase;

    public static MaterialConsumptionReportDto Build(DateOnly dateFrom, DateOnly dateTo, int unclosedShiftCount,
        IReadOnlyList<MaterialReportTask> tasks, IReadOnlyDictionary<Guid, MaterialInfo> materials)
    {
        // Наличие плана и факта определяется по штукам: задание с нулевыми весами тоже попадает в отчёт.
        // Задание только с наладкой тоже расход: с наладочным браком — при любых весах, с одними литниками — когда
        // их масса не нулевая (BL-21).
        var reported = tasks
            .Where(t => t.Plan.Quantity > 0 || t.PreliminaryQuantity > 0 || ClosedQuantity(t) > 0
                        || t.ClosedShifts.Any(s => s.Output.SetupScrapParts > 0 || s.Output.FactGrams > 0))
            .ToList();

        return new MaterialConsumptionReportDto
        {
            DateFrom = dateFrom,
            DateTo = dateTo,
            UnclosedShiftCount = unclosedShiftCount,
            Groups = BuildGroups(reported, materials),
            Deviations = BuildDeviations(reported.Where(t => ClosedQuantity(t) > 0), materials),
            Warnings = BuildWarnings(tasks, reported)
        };
    }

    private static long ClosedQuantity(MaterialReportTask task) => task.ClosedShifts.Sum(s => s.Output.Quantity);

    // ── Часть 1. Расход за период ──

    private static List<MaterialConsumptionGroupDto> BuildGroups(IReadOnlyList<MaterialReportTask> tasks,
        IReadOnlyDictionary<Guid, MaterialInfo> materials)
    {
        var plan = Sum(tasks, t => t.Plan.MassGrams);
        var fact = Sum(tasks, t => t.ClosedShifts.Sum(s => s.Output.FactGrams) + t.PreliminaryGrams);
        var preliminary = Sum(tasks, t => t.PreliminaryGrams);

        // Раскладка любой массы даёт один и тот же набор материалов рецепта, поэтому ключи плана полны.
        var rows = plan.Keys.Select(key =>
        {
            var info = Info(key, materials);
            var row = new MaterialConsumptionRowDto
            {
                MaterialId = key.Id,
                Name = info?.Name ?? UnspecifiedName,
                Article = info?.Article,
                IsActive = info?.IsActive ?? true
            };
            Fill(row, plan[key], fact[key], preliminary[key]);
            return (Row: row, Type: GroupType(info));
        }).ToList();

        return GroupOrder
            .Select(type => (Type: type, Materials: rows
                .Where(r => r.Type == type)
                .Select(r => r.Row)
                .OrderBy(r => r.Name, NameComparer)
                .ThenBy(r => r.Article, NameComparer)
                .ToList()))
            .Where(g => g.Materials.Count > 0)
            .Select(g =>
            {
                var total = new MaterialConsumptionAmountsDto();
                Fill(total, g.Materials.Sum(m => m.PlanGrams), g.Materials.Sum(m => m.FactGrams),
                    g.Materials.Sum(m => m.PreliminaryGrams));
                return new MaterialConsumptionGroupDto { Type = g.Type, Total = total, Materials = g.Materials };
            })
            .ToList();
    }

    private static Dictionary<MaterialKey, decimal> Sum(IReadOnlyList<MaterialReportTask> tasks,
        Func<MaterialReportTask, decimal> mass) =>
        tasks.SelectMany(t => MaterialAllocation.Allocate(mass(t), t.Recipe))
            .GroupBy(s => new MaterialKey(s.MaterialId))
            .ToDictionary(g => g.Key, g => g.Sum(s => s.Grams));

    private static void Fill(MaterialConsumptionAmountsDto target, decimal plan, decimal fact, decimal preliminary)
    {
        target.PlanGrams = plan;
        target.FactGrams = fact;
        target.PreliminaryGrams = preliminary;
        target.DeviationGrams = fact - plan;
        target.DeviationPercent = Percent(fact - plan, plan);
    }

    // ── Часть 2. Отклонение от нормы по закрытым сменам ──

    /// <summary>Масса одного материала по одному заданию в закрытых сменах.</summary>
    private sealed record TaskMaterial(MaterialReportTask Task, Guid? MaterialId, decimal NormGrams, decimal FactGrams);

    private static List<MaterialDeviationDto> BuildDeviations(IEnumerable<MaterialReportTask> tasks,
        IReadOnlyDictionary<Guid, MaterialInfo> materials) =>
        tasks.SelectMany(SplitByMaterial)
            .GroupBy(x => new MaterialKey(x.MaterialId))
            .Select(g =>
            {
                var info = Info(g.Key, materials);
                var norm = g.Sum(x => x.NormGrams);
                var overrun = g.Sum(x => x.FactGrams) - norm;
                return new MaterialDeviationDto
                {
                    MaterialId = g.Key.Id,
                    Name = info?.Name ?? UnspecifiedName,
                    Article = info?.Article,
                    IsActive = info?.IsActive ?? true,
                    OverrunGrams = overrun,
                    OverrunPercent = Percent(overrun, norm),
                    Products = BuildProducts(g)
                };
            })
            .OrderByDescending(m => m.OverrunGrams)
            .ThenBy(m => m.Name, NameComparer)
            .ThenBy(m => m.Article, NameComparer)
            .ToList();

    private static IEnumerable<TaskMaterial> SplitByMaterial(MaterialReportTask task)
    {
        var norm = MaterialAllocation.Allocate(task.ClosedShifts.Sum(s => s.Output.NormGrams), task.Recipe);
        var fact = MaterialAllocation.Allocate(task.ClosedShifts.Sum(s => s.Output.FactGrams), task.Recipe);

        // Обе раскладки идут по одному рецепту, поэтому доли совпадают по порядку.
        return norm.Zip(fact, (n, f) => new TaskMaterial(task, n.MaterialId, n.Grams, f.Grams));
    }

    private static List<ProductDeviationDto> BuildProducts(IEnumerable<TaskMaterial> items) =>
        items.GroupBy(x => x.Task.ProductId)
            .Select(g =>
            {
                var product = new ProductDeviationDto
                {
                    ProductId = g.Key,
                    ProductFullArticle = g.First().Task.ProductFullArticle,
                    Tasks = g.Select(BuildTask)
                        .OrderByDescending(t => t.OverrunGrams)
                        .ThenBy(t => t.ImmName, NameComparer)
                        .ThenBy(t => t.ReleaseFrom)
                        .ToList()
                };
                Fill(product, product.Tasks.Sum(t => t.PlanQuantity), product.Tasks.Sum(t => t.FactQuantity),
                    g.Sum(x => x.NormGrams), g.Sum(x => x.FactGrams));
                return product;
            })
            .OrderByDescending(p => p.OverrunGrams)
            .ThenBy(p => p.ProductFullArticle, NameComparer)
            .ToList();

    private static TaskDeviationDto BuildTask(TaskMaterial item)
    {
        var shifts = item.Task.ClosedShifts;
        var releaseDates = shifts.Where(s => s.Output.Quantity > 0).Select(s => s.ShiftDate).ToList();
        var result = new TaskDeviationDto
        {
            TaskId = item.Task.TaskId,
            ImmName = item.Task.ImmName,
            ReleaseFrom = releaseDates.Min(),
            ReleaseTo = releaseDates.Max(),
            HasManualOutput = shifts.Any(s => s.Output.ShowManualMark),
            AutomaticQuantity = shifts.Sum(s => (long)s.Output.AutomaticQuantity)
        };
        Fill(result, item.Task.ClosedPlanQuantity, ClosedQuantity(item.Task), item.NormGrams, item.FactGrams);
        return result;
    }

    /// <param name="factQuantity">Больше нуля: задания без выпуска в дерево не попадают.</param>
    private static void Fill(DeviationNumbersDto target, long planQuantity, long factQuantity,
        decimal normGrams, decimal factGrams)
    {
        target.PlanQuantity = planQuantity;
        target.FactQuantity = factQuantity;
        target.NormGramsPerPart = normGrams / factQuantity;
        target.FactGramsPerPart = factGrams / factQuantity;
        target.OverrunGrams = factGrams - normGrams;
        target.OverrunPercent = Percent(factGrams - normGrams, normGrams);
    }

    // ── Предупреждения ──

    private static List<MaterialReportWarningDto> BuildWarnings(IReadOnlyList<MaterialReportTask> all,
        IReadOnlyList<MaterialReportTask> reported)
    {
        var recipe = reported
            .Select(t => (Task: t, Issue: MaterialAllocation.Check(t.Recipe)))
            .Where(x => x.Issue != RecipeIssue.None)
            .Select(x => Warning(x.Task, WarningKind(x.Issue)));

        // Расхождение проверяется у всех заданий: циклы могли появиться там, где рапорт показывает ноль.
        var mismatch = all.SelectMany(t => t.ClosedShifts
            .Where(s => s.CyclesQuantity != s.Output.AutomaticQuantity)
            .Select(s =>
            {
                var warning = Warning(t, MaterialReportWarningKinds.ClosedOutputMismatch);
                warning.ShiftDate = s.ShiftDate;
                warning.ShiftNumber = s.ShiftNumber;
                warning.ReportQuantity = s.Output.AutomaticQuantity;
                warning.CyclesQuantity = s.CyclesQuantity;
                return warning;
            }));

        return recipe.Concat(mismatch)
            .OrderBy(w => w.ProductFullArticle, NameComparer)
            .ThenBy(w => w.ImmName, NameComparer)
            .ThenBy(w => w.ShiftDate)
            .ThenBy(w => w.ShiftNumber)
            .ToList();
    }

    private static MaterialReportWarningDto Warning(MaterialReportTask task, string kind) => new()
    {
        Kind = kind,
        TaskId = task.TaskId,
        ImmName = task.ImmName,
        ProductFullArticle = task.ProductFullArticle
    };

    // ── Общее ──

    /// <summary>Ключ группировки: <c>Id == null</c> — «Материал не указан».</summary>
    private readonly record struct MaterialKey(Guid? Id);

    private static MaterialInfo? Info(MaterialKey key, IReadOnlyDictionary<Guid, MaterialInfo> materials) =>
        key.Id is { } id ? materials[id] : null;

    internal static string WarningKind(RecipeIssue issue) => issue switch
    {
        RecipeIssue.NoRecipe => MaterialReportWarningKinds.NoRecipe,
        RecipeIssue.PlasticSumBelow100 => MaterialReportWarningKinds.PlasticSumBelow100,
        _ => MaterialReportWarningKinds.PlasticSumAbove100
    };

    internal static string GroupType(MaterialInfo? info) => info?.Type switch
    {
        null => MaterialGroupTypes.Unspecified,
        MaterialType.Colorant => MaterialGroupTypes.Colorant,
        _ => MaterialGroupTypes.Plastic
    };

    /// <summary>Проценты от базы; при нулевой базе процента нет.</summary>
    private static decimal? Percent(decimal value, decimal @base) => @base == 0m ? null : value / @base * 100m;
}
