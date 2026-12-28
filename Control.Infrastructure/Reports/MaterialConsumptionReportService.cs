using System.Data;
using Microsoft.EntityFrameworkCore;
using Control.Core.DTOs.Report;
using Control.Core.Entities;
using Control.Core.Interfaces;
using Control.Core.Policies;
using Control.Infrastructure.Data;

namespace Control.Infrastructure.Reports;

/// <summary>
/// Загрузка данных отчёта о расходе материалов (BL-57): закрытые сменные рапорты, циклы вне рапортов
/// и задания периода. Расчёт — в <see cref="MaterialConsumptionReportBuilder"/>. В БД ничего не пишет.
/// </summary>
public class MaterialConsumptionReportService : IMaterialConsumptionReportService
{
    private readonly ControlDbContext _context;
    private readonly IFactoryClock _clock;

    public MaterialConsumptionReportService(ControlDbContext context, IFactoryClock clock)
    {
        _context = context;
        _clock = clock;
    }

    /// <summary>Строка закрытого рапорта и выпуск по циклам задания в окне той же смены.</summary>
    private sealed record ClosedRow(ShiftClosureEntry Entry, DateOnly ShiftDate, int ShiftNumber, int CyclesQuantity);

    /// <summary>Факт задания вне закрытых рапортов.</summary>
    private sealed record Preliminary(Guid TaskId, int Cycles, long Quantity);

    public async Task<MaterialConsumptionReportDto> GetAsync(DateOnly dateFrom, DateOnly dateTo,
        CancellationToken ct = default)
    {
        if (dateFrom > dateTo)
            throw new ArgumentException("Дата начала периода позже даты окончания");

        var now = _clock.UtcNow;

        // Один снимок на все чтения: закрытие смены между запросами не должно
        // ни потерять её расход, ни посчитать его дважды.
        await using var transaction =
            await _context.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct);

        var dayAfter = dateTo.AddDays(1);
        var savedDays = await _context.ShiftPlanDays.AsNoTracking()
            .Include(d => d.Items).ThenInclude(i => i.Closure)
            .Where(d => d.ShiftDate >= dateFrom && d.ShiftDate <= dayAfter)
            .ToListAsync(ct);
        var shifts = await _context.Shifts.AsNoTracking().ToListAsync(ct);
        var period = MaterialReportPeriod.Resolve(dateFrom, dateTo, savedDays, shifts, now);

        var closedRows = await LoadClosedRowsAsync(dateFrom, dateTo, ct);
        var setupScrap = await LoadSetupScrapAsync(dateFrom, dateTo, ct);
        var preliminary = await LoadPreliminaryAsync(period, ct);
        var tasks = await LoadTasksAsync(period,
            closedRows.Select(r => r.Entry.ShiftTaskId).Concat(preliminary.Select(p => p.TaskId)), ct);

        await transaction.CommitAsync(ct);

        var closedWindows = savedDays
            .Where(d => d.ShiftDate <= dateTo)
            .SelectMany(d => d.Items)
            .Where(i => i.Closure is { State: ShiftClosureState.Closed })
            .Select(i => ClosedShiftWindow.Of(i.StartAtUtc, i.EndAtUtc, i.Closure!.ClosedAt!.Value))
            .ToList();

        var closedByTask = closedRows.ToLookup(r => r.Entry.ShiftTaskId);
        var preliminaryByTask = preliminary.ToDictionary(p => p.TaskId);
        var reportTasks = tasks
            .Select(t => ToReportTask(t, period, now, closedWindows, closedByTask[t.Id],
                preliminaryByTask.GetValueOrDefault(t.Id), setupScrap))
            .ToList();

        var materials = tasks
            .SelectMany(t => t.RecipeIngredients)
            .Select(i => i.Material!)
            .DistinctBy(m => m.Id)
            .ToDictionary(m => m.Id, m => new MaterialInfo(m.Id, m.Name, m.Article, m.Type, m.IsActive));

        return MaterialConsumptionReportBuilder.Build(dateFrom, dateTo, period.UnclosedShiftCount,
            reportTasks, materials);
    }

    /// <summary>Строка закрытого рапорта с окном факта её смены.</summary>
    private sealed class ClosedEntry
    {
        public ShiftClosureEntry Entry { get; init; } = null!;
        public DateOnly ShiftDate { get; init; }
        public int ShiftNumber { get; init; }
        public DateTime Start { get; init; }
        public DateTime FactEnd { get; init; }
    }

    /// <summary>Окно <c>[Start, FactEnd)</c> — правило <see cref="ClosedShiftWindow.Of"/> для запросов к БД.</summary>
    private IQueryable<ClosedEntry> ClosedEntries() =>
        _context.ShiftClosureEntries.AsNoTracking()
            .Where(e => e.ShiftClosure.State == ShiftClosureState.Closed && e.ShiftClosure.ClosedAt != null)
            .Select(e => new ClosedEntry
            {
                Entry = e,
                ShiftDate = e.ShiftClosure.ShiftPlanItem.Day.ShiftDate,
                ShiftNumber = e.ShiftClosure.ShiftPlanItem.Position,
                Start = e.ShiftClosure.ShiftPlanItem.StartAtUtc,
                FactEnd = e.ShiftClosure.ClosedAt!.Value < e.ShiftClosure.ShiftPlanItem.EndAtUtc
                    ? e.ShiftClosure.ClosedAt!.Value
                    : e.ShiftClosure.ShiftPlanItem.EndAtUtc
            });

    private async Task<List<ClosedRow>> LoadClosedRowsAsync(DateOnly dateFrom, DateOnly dateTo,
        CancellationToken ct) =>
        await ClosedEntries()
            .Where(x => x.ShiftDate >= dateFrom && x.ShiftDate <= dateTo)
            .Select(x => new ClosedRow(
                x.Entry,
                x.ShiftDate,
                x.ShiftNumber,
                _context.ImmCycles
                    .Where(c => c.TaskId == x.Entry.ShiftTaskId && c.IsSuccessful && c.EndTime != null
                                && c.EndTime >= x.Start && c.EndTime < x.FactEnd)
                    .Select(CycleOutput.QuantityQuery)
                    .Sum(q => (int?)q) ?? 0))
            .ToListAsync(ct);

    /// <summary>
    /// Наладочные смыкания в окнах строк закрытых рапортов — по Id строки. Брак в выпуск строки не входит,
    /// но материал на него потрачен (BL-21).
    /// </summary>
    private async Task<Dictionary<Guid, SetupScrap>> LoadSetupScrapAsync(DateOnly dateFrom, DateOnly dateTo,
        CancellationToken ct)
    {
        var cycles =
            from x in ClosedEntries()
            join c in _context.ImmCycles on (Guid?)x.Entry.ShiftTaskId equals c.TaskId
            where x.ShiftDate >= dateFrom && x.ShiftDate <= dateTo
                  && c.SetupGoodQuantity != null && c.IsSuccessful && c.EndTime != null
                  && c.EndTime >= x.Start && c.EndTime < x.FactEnd
            select new
            {
                EntryId = x.Entry.Id,
                Parts = (long)(c.Cavities > 0 ? c.Cavities : c.Mold!.Cavities),
                Good = (long)c.SetupGoodQuantity!.Value
            };

        var rows = await cycles
            .GroupBy(x => x.EntryId)
            .Select(g => new
            {
                EntryId = g.Key,
                Cycles = g.Count(),
                Parts = g.Sum(x => x.Parts),
                Good = g.Sum(x => x.Good)
            })
            .ToListAsync(ct);

        return rows.ToDictionary(r => r.EntryId, r => new SetupScrap(r.Parts - r.Good, r.Cycles, r.Good));
    }

    /// <summary>
    /// Успешные циклы периода, не вошедшие ни в один закрытый рапорт, — агрегатом по заданиям.
    /// Соединение идёт от заданий, чтобы работал индекс циклов <c>(TaskId, EndTime)</c>.
    /// </summary>
    private async Task<List<Preliminary>> LoadPreliminaryAsync(MaterialReportPeriod period, CancellationToken ct)
    {
        var start = period.StartUtc;
        var end = period.EndUtc;
        var closed = ClosedEntries();

        var cycles =
            from t in _context.ShiftTasks
            join c in _context.ImmCycles on (Guid?)t.Id equals c.TaskId
            where c.IsSuccessful && c.EndTime != null && c.EndTime >= start && c.EndTime < end
                  && !closed.Any(x => x.Entry.ShiftTaskId == t.Id
                      && c.EndTime >= x.Start && c.EndTime < x.FactEnd)
            select new { TaskId = t.Id, Quantity = (long)(c.Cavities > 0 ? c.Cavities : c.Mold!.Cavities) };

        var rows = await cycles
            .GroupBy(x => x.TaskId)
            .Select(g => new { TaskId = g.Key, Cycles = g.Count(), Quantity = g.Sum(x => x.Quantity) })
            .ToListAsync(ct);

        return rows.Select(r => new Preliminary(r.TaskId, r.Cycles, r.Quantity)).ToList();
    }

    /// <summary>Задания, активные в периоде, и задания с фактом — даже если их окно вне периода.</summary>
    private async Task<List<ShiftTask>> LoadTasksAsync(MaterialReportPeriod period, IEnumerable<Guid> factTaskIds,
        CancellationToken ct)
    {
        var query = _context.ShiftTasks.AsNoTracking()
            .Include(t => t.Imm)
            .Include(t => t.Product)
            .Include(t => t.RecipeIngredients).ThenInclude(i => i.Material);

        var tasks = await query
            .Where(TaskActivityWindow.OverlapsPeriod(period.StartUtc, period.EndUtc))
            .ToListAsync(ct);

        var missing = factTaskIds.Except(tasks.Select(t => t.Id)).ToList();
        if (missing.Count > 0)
            tasks.AddRange(await query.Where(t => missing.Contains(t.Id)).ToListAsync(ct));

        return tasks;
    }

    private static MaterialReportTask ToReportTask(ShiftTask task, MaterialReportPeriod period, DateTime now,
        IReadOnlyList<ClosedShiftWindow> closedWindows, IEnumerable<ClosedRow> closedRows, Preliminary? preliminary,
        IReadOnlyDictionary<Guid, SetupScrap> setupScrap)
    {
        var release = TaskActivityWindow.Release(task, now);

        TaskPlanAmount Plan(DateTime from, DateTime to) => TaskPeriodPlan.CalculateAmount(release,
            task.PlanQuantity, task.Cavities, task.PlannedFullCycleSeconds,
            task.PartWeightGrams, task.RunnerWeightGrams, from, to);

        var recipe = task.RecipeIngredients
            .OrderBy(i => i.SortOrder)
            .Select(i => new RecipeRow(i.MaterialId, i.Material!.Type, i.Material.IsActive, i.Percent))
            .ToList();

        var closedShifts = closedRows
            .Select(r => new ClosedTaskShift(r.ShiftDate, r.ShiftNumber,
                ShiftClosureMaterialFact.Calculate(r.Entry, task.PartWeightGrams, task.RunnerWeightGrams,
                    setupScrap.GetValueOrDefault(r.Entry.Id)),
                r.CyclesQuantity))
            .ToList();

        var preliminaryQuantity = preliminary?.Quantity ?? 0;
        var preliminaryGrams = preliminary is null
            ? 0m
            : preliminary.Quantity * task.PartWeightGrams + preliminary.Cycles * task.RunnerWeightGrams;

        return new MaterialReportTask(task.Id, task.Imm.Name, task.ProductId, task.Product!.FullArticle, recipe,
            Plan(period.StartUtc, period.EndUtc),
            closedWindows.Sum(w => (long)Plan(w.Start, w.FactEnd).Quantity),
            preliminaryQuantity, preliminaryGrams, closedShifts);
    }
}
