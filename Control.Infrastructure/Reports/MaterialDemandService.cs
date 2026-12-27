using Microsoft.EntityFrameworkCore;
using Control.Core.DTOs.Planning;
using Control.Core.Entities;
using Control.Core.Interfaces;
using Control.Core.Policies;
using Control.Infrastructure.Data;
using TaskStatus = Control.Core.Enums.TaskStatus;

namespace Control.Infrastructure.Reports;

/// <summary>
/// Загрузка данных для потребности в сырье (BL-54). Очередь просроченных и темп выпуска берутся из тех же
/// сервисов, что у план-графика, поэтому сроки совпадают с Ганттом. Расчёт — в <see cref="MaterialDemandBuilder"/>.
/// </summary>
public class MaterialDemandService : IMaterialDemandService
{
    private const int DefaultDays = 7;

    private readonly ControlDbContext _context;
    private readonly IFactoryClock _clock;
    private readonly IPlanConflictService _conflicts;
    private readonly IReleaseForecastService _forecasts;

    public MaterialDemandService(ControlDbContext context, IFactoryClock clock, IPlanConflictService conflicts,
        IReleaseForecastService forecasts)
    {
        _context = context;
        _clock = clock;
        _conflicts = conflicts;
        _forecasts = forecasts;
    }

    public async Task<MaterialDemandDto> GetAsync(DateOnly? dateFrom, DateOnly? dateTo,
        CancellationToken ct = default)
    {
        var now = _clock.UtcNow;
        var schedule = await _clock.GetScheduleAsync(ct);
        var shifts = await _context.Shifts.AsNoTracking().ToListAsync(ct);

        var from = dateFrom ?? await CurrentShiftDateAsync(schedule, shifts, now, ct);
        var to = dateTo ?? from.AddDays(DefaultDays - 1);
        if (from > to)
            throw new ArgumentException("Дата начала периода позже даты окончания");
        if (to.DayNumber - from.DayNumber >= IMaterialDemandService.MaxDays)
            throw new ArgumentException($"Период не может быть длиннее {IMaterialDemandService.MaxDays} суток");

        var columns = await ShiftsAsync(from, to, schedule, shifts, ct);
        var tasks = await _context.ShiftTasks.AsNoTracking()
            .Include(t => t.Imm)
            .Include(t => t.Product)
            .Include(t => t.RecipeIngredients).ThenInclude(i => i.Material)
            .Where(t => OpenTaskStatuses.All.Contains(t.Status))
            .AsSplitQuery()
            .ToListAsync(ct);
        var queue = (await _conflicts.GetAllAsync(now, ct)).OverdueForecasts;
        var forecasts = await _forecasts.CalculateAsync(
            tasks.Where(t => t.Status == TaskStatus.InProgress).Select(t => t.Id).ToList(), now, ct);

        var demandTasks = tasks
            .Select(t => ToDemandTask(t, schedule, queue.GetValueOrDefault(t.Id), forecasts.GetValueOrDefault(t.Id), now))
            .OfType<DemandTask>()
            .ToList();
        var materials = tasks
            .SelectMany(t => t.RecipeIngredients)
            .Select(i => i.Material!)
            .DistinctBy(m => m.Id)
            .ToDictionary(m => m.Id, m => new MaterialInfo(m.Id, m.Name, m.Article, m.Type, m.IsActive));

        return MaterialDemandBuilder.Build(from, to, now, columns, demandTasks, materials);
    }

    /// <summary>Дата идущей смены: ночью это вчерашняя заводская дата, и остаток её смены терять нельзя.</summary>
    private async Task<DateOnly> CurrentShiftDateAsync(FactorySchedule schedule, List<Shift> shifts, DateTime now,
        CancellationToken ct)
    {
        var today = DateOnly.FromDateTime(schedule.ToLocal(now));
        var recent = await ShiftsAsync(today.AddDays(-1), today, schedule, shifts, ct);
        return recent.LastOrDefault(s => s.StartUtc <= now)?.ShiftDate ?? today;
    }

    private async Task<IReadOnlyList<DemandShift>> ShiftsAsync(DateOnly from, DateOnly to, FactorySchedule schedule,
        List<Shift> shifts, CancellationToken ct)
    {
        var dayAfter = to.AddDays(1);
        var savedDays = await _context.ShiftPlanDays.AsNoTracking()
            .Include(d => d.Items)
            .Where(d => d.ShiftDate >= from && d.ShiftDate <= dayAfter)
            .ToListAsync(ct);
        return MaterialDemandPeriod.Shifts(from, to, savedDays, shifts, schedule.TimeZone);
    }

    private static DemandTask? ToDemandTask(ShiftTask task, FactorySchedule schedule, OccupancySegment? queued,
        ReleaseForecastResult? forecast, DateTime now)
    {
        var plannedStart = schedule.PlannedStartUtc(task.PlannedDate, task.PlannedSetupStartTime);
        var release = FutureRelease.Resolve(
            new FutureReleaseTask(task.Status, plannedStart, task.SetupStartedAt, task.PlannedSetupMinutes,
                task.PlanQuantity, task.ActualQuantity, task.Cavities, task.PlannedFullCycleSeconds),
            queued, forecast, now);
        if (release is null)
            return null;

        var recipe = task.RecipeIngredients
            .OrderBy(i => i.SortOrder)
            .Select(i => new RecipeRow(i.MaterialId, i.Material!.Type, i.Material.IsActive, i.Percent))
            .ToList();
        return new DemandTask(task.Id, task.ImmId, task.Imm.Name, task.Product!.FullArticle, recipe, release,
            task.PartWeightGrams, task.RunnerWeightGrams,
            task.Status == TaskStatus.Planned && now > plannedStart);
    }
}
