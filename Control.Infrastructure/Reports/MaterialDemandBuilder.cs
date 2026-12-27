using Control.Core.DTOs.Planning;
using Control.Core.DTOs.Report;
using Control.Core.Policies;

namespace Control.Infrastructure.Reports;

/// <summary>Задание с оставшимся выпуском для потребности в сырье.</summary>
internal sealed record DemandTask(Guid TaskId, Guid ImmId, string ImmName, string ProductFullArticle,
    IReadOnlyList<RecipeRow> Recipe, FutureRelease Release, decimal PartWeightGrams, decimal RunnerWeightGrams,
    bool IsOverdueNotIssued);

/// <summary>Чистая сборка потребности в сырье (BL-54). Массу по материалам раскладывает <see cref="MaterialAllocation"/>.</summary>
internal static class MaterialDemandBuilder
{
    private static readonly StringComparer NameComparer = StringComparer.OrdinalIgnoreCase;

    private sealed record Demand(DemandTask Task, IReadOnlyList<TaskPlanAmount> Amounts);

    public static MaterialDemandDto Build(DateOnly dateFrom, DateOnly dateTo, DateTime nowUtc,
        IReadOnlyList<DemandShift> shifts, IReadOnlyList<DemandTask> tasks,
        IReadOnlyDictionary<Guid, MaterialInfo> materials)
    {
        // Прошедшие смены не показываются: для них есть отчёт «Расход материалов».
        var columns = shifts.Where(s => s.UntilUtc > nowUtc).ToList();

        var demands = tasks
            .Select(t => new Demand(t, columns
                .Select(c => t.Release.Amount(t.PartWeightGrams, t.RunnerWeightGrams, c.StartUtc, c.UntilUtc))
                .ToList()))
            .Where(d => d.Amounts.Any(a => a.Quantity > 0))
            .ToList();

        return new MaterialDemandDto
        {
            DateFrom = dateFrom,
            DateTo = dateTo,
            Now = nowUtc,
            Columns = columns.Select(c => new MaterialDemandColumnDto
            {
                ShiftDate = c.ShiftDate, ShiftNumber = c.Number, StartAt = c.StartUtc, EndAt = c.EndUtc,
                TimeZoneId = c.TimeZoneId, IsCurrent = c.StartUtc <= nowUtc
            }).ToList(),
            Groups = BuildGroups(demands, columns.Count, materials),
            Imms = demands.GroupBy(d => d.Task.ImmId)
                .Select(g => new MaterialDemandImmDto
                {
                    ImmId = g.Key,
                    ImmName = g.First().Task.ImmName,
                    Groups = BuildGroups(g.ToList(), columns.Count, materials)
                })
                .OrderBy(i => i.ImmName, NameComparer)
                .ToList(),
            Warnings = demands.SelectMany(d => Warnings(d.Task))
                .OrderBy(w => w.ProductFullArticle, NameComparer)
                .ThenBy(w => w.ImmName, NameComparer)
                .ToList()
        };
    }

    private static List<MaterialDemandGroupDto> BuildGroups(IReadOnlyList<Demand> demands, int columnCount,
        IReadOnlyDictionary<Guid, MaterialInfo> materials)
    {
        // Ключ материала — Guid?, null («Материал не указан») в словаре недопустим, поэтому Lookup.
        var shares = demands
            .SelectMany(d => d.Amounts.SelectMany((amount, column) => MaterialAllocation
                .Allocate(amount.MassGrams, d.Task.Recipe)
                .Select(s => (s.MaterialId, Column: column, s.Grams))))
            .ToLookup(s => s.MaterialId);

        return shares
            .Select(g =>
            {
                var info = g.Key is { } id ? materials[id] : null;
                var grams = new decimal[columnCount];
                foreach (var share in g)
                    grams[share.Column] += share.Grams;
                return (Type: MaterialConsumptionReportBuilder.GroupType(info), Row: new MaterialDemandRowDto
                {
                    MaterialId = g.Key,
                    Name = info?.Name ?? MaterialConsumptionReportBuilder.UnspecifiedName,
                    Article = info?.Article,
                    IsActive = info?.IsActive ?? true,
                    Grams = grams.ToList(),
                    TotalGrams = grams.Sum()
                });
            })
            .GroupBy(x => x.Type, x => x.Row)
            .OrderBy(g => Array.IndexOf(MaterialConsumptionReportBuilder.GroupOrder, g.Key))
            .Select(g => new MaterialDemandGroupDto
            {
                Type = g.Key,
                Materials = g.OrderBy(r => r.Name, NameComparer).ThenBy(r => r.Article, NameComparer).ToList(),
                Total = new MaterialDemandAmountsDto
                {
                    Grams = Enumerable.Range(0, columnCount).Select(i => g.Sum(r => r.Grams[i])).ToList(),
                    TotalGrams = g.Sum(r => r.TotalGrams)
                }
            })
            .ToList();
    }

    private static IEnumerable<MaterialDemandWarningDto> Warnings(DemandTask task)
    {
        var issue = MaterialAllocation.Check(task.Recipe);
        if (issue != RecipeIssue.None)
            yield return Warning(task, MaterialConsumptionReportBuilder.WarningKind(issue));
        if (task.Release.CycleSeconds is null)
            yield return Warning(task, MaterialDemandWarningKinds.UnknownCycle);
        if (task.IsOverdueNotIssued)
            yield return Warning(task, MaterialDemandWarningKinds.OverdueNotIssued);
    }

    private static MaterialDemandWarningDto Warning(DemandTask task, string kind) => new()
    {
        Kind = kind, TaskId = task.TaskId, ImmName = task.ImmName, ProductFullArticle = task.ProductFullArticle
    };
}
