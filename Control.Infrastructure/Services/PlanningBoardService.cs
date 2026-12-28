using Microsoft.EntityFrameworkCore;
using Control.Core.DTOs.Planning;
using Control.Core.DTOs.Tasks;
using Control.Core.Entities;
using Control.Core.Enums;
using Control.Core.Interfaces;
using Control.Core.Policies;
using Control.Infrastructure.Data;
using TaskStatus = Control.Core.Enums.TaskStatus;

namespace Control.Infrastructure.Services;

public class PlanningBoardService : IPlanningBoardService
{
    private readonly ControlDbContext _context;
    private readonly IFactoryClock _factoryClock;
    private readonly IReleaseForecastService _releaseForecast;
    private readonly IPlanConflictService _conflicts;

    public PlanningBoardService(ControlDbContext context, IFactoryClock factoryClock,
                                IReleaseForecastService releaseForecast, IPlanConflictService conflicts)
    {
        _context = context;
        _factoryClock = factoryClock;
        _releaseForecast = releaseForecast;
        _conflicts = conflicts;
    }

    public async Task<PlanningBoardDto> GetBoardAsync(DateTime fromUtc, DateTime toUtc, DateTime now,
                                                      CancellationToken ct = default) =>
        await BuildBoardAsync(fromUtc, toUtc, now, await _conflicts.GetAllAsync(now, ct), ct);

    public async Task<OrdersBoardDto> GetOrdersBoardAsync(DateTime fromUtc, DateTime toUtc, DateTime now,
                                                          Guid? orderId = null, CancellationToken ct = default)
    {
        var conflicts = await _conflicts.GetAllAsync(now, ct);
        var board = await BuildBoardAsync(fromUtc, toUtc, now, conflicts, ct);

        // Активные — всегда (предупреждения не зависят от периода), прочие — только с заданиями на доске или запрошенный
        var shownOrderIds = board.Rows.SelectMany(r => r.Tasks)
            .Where(t => t.Task.OrderId != null).Select(t => t.Task.OrderId!.Value).Distinct().ToList();
        if (orderId is Guid requested)
            shownOrderIds.Add(requested);
        var orders = await _context.Orders
            .AsNoTracking()
            .Include(o => o.Product).ThenInclude(p => p!.ProductType)
            .Where(o => o.Status == OrderStatus.Active || shownOrderIds.Contains(o.Id))
            .ToListAsync(ct);
        return new OrdersBoardDto
        {
            Board = board,
            Orders = await CoverOrdersAsync(orders, conflicts, now, ct)
        };
    }

    public async Task<IReadOnlyList<BoardOrderDto>> GetOrderWarningsAsync(DateTime now, CancellationToken ct = default)
    {
        var orders = await _context.Orders
            .AsNoTracking()
            .Include(o => o.Product).ThenInclude(p => p!.ProductType)
            .Where(o => o.Status == OrderStatus.Active)
            .ToListAsync(ct);
        var covered = await CoverOrdersAsync(orders, await _conflicts.GetAllAsync(now, ct), now, ct);
        return covered.Where(o => o.ShortageQuantity > 0 || o.LateSeconds != null).ToList();
    }

    public async Task<IReadOnlyDictionary<Guid, OrderForecast>> GetOrderForecastsAsync(
        IReadOnlyCollection<Guid> orderIds, DateTime now, CancellationToken ct = default)
    {
        var orders = await _context.Orders
            .AsNoTracking()
            .Where(o => o.Status == OrderStatus.Active && orderIds.Contains(o.Id))
            .ToListAsync(ct);
        if (orders.Count == 0)
            return new Dictionary<Guid, OrderForecast>();

        var covered = await CoverOrdersAsync(orders, await _conflicts.GetAllAsync(now, ct), now, ct);
        return covered.Where(o => o.ForecastAt != null)
            .ToDictionary(o => o.Id, o => new OrderForecast(o.ForecastAt!.Value, o.ForecastDate!.Value, o.ForecastAt > o.DueAt));
    }

    // Покрытие, предупреждения и прогноз — одни и те же для план-графика и списка заказов
    private async Task<List<BoardOrderDto>> CoverOrdersAsync(List<Order> orders, PlanConflictResult conflicts, DateTime now,
                                                             CancellationToken ct)
    {
        var schedule = await _factoryClock.GetScheduleAsync(ct);
        var orderIds = orders.Select(o => o.Id).ToList();
        var tasks = await _context.ShiftTasks
            .AsNoTracking()
            .Where(t => t.OrderId != null && orderIds.Contains(t.OrderId.Value))
            .ToListAsync(ct);
        var forecasts = await _releaseForecast.CalculateAsync(
            tasks.Where(t => t.Status == TaskStatus.InProgress).Select(t => t.Id).ToList(), now, ct);

        var byOrder = tasks.ToLookup(t => t.OrderId!.Value, t => ToOrderTask(t, schedule, forecasts, conflicts, now));
        return orders.Select(o => ToOrderDto(o, byOrder[o.Id], schedule, now))
            .OrderBy(o => o.DueAt).ThenBy(o => o.Number).ThenBy(o => o.Id)
            .ToList();
    }

    private static OrderTaskInput ToOrderTask(ShiftTask t, FactorySchedule schedule,
        IReadOnlyDictionary<Guid, ReleaseForecastResult> forecasts, PlanConflictResult conflicts, DateTime now)
    {
        var plannedStart = schedule.PlannedStartUtc(t.PlannedDate, t.PlannedSetupStartTime);
        var plan = TaskPlanCalculator.Calculate(plannedStart, t.PlannedSetupMinutes, t.PlanQuantity,
            t.Cavities, t.PlannedFullCycleSeconds, t.ReleaseBufferFixedMinutes, t.ReleaseBufferPercent);
        forecasts.TryGetValue(t.Id, out var forecast);
        var timing = PlanningBoardCalculator.Build(plannedStart, plan, Facts(t), forecast, now,
                                                   conflicts.OverdueForecasts.GetValueOrDefault(t.Id));
        return new OrderTaskInput(t.Id, t.Status, t.PlanQuantity, t.ActualQuantity - t.DefectQuantity,
                                  OrderCoverage.TaskEnd(timing, t.CompletedAt ?? t.ClosedAt),
                                  OrderCoverage.NotBefore(t.Status, timing.Plan, now), plan.PlannedEndAt != null);
    }

    private static BoardOrderDto ToOrderDto(Order o, IEnumerable<OrderTaskInput> tasks, FactorySchedule schedule, DateTime now)
    {
        var dueDate = DateOnly.FromDateTime(schedule.ToLocal(o.DueDate));
        var dueAt = schedule.PlannedStartUtc(dueDate, TimeOnly.MinValue);
        var isActive = o.Status == OrderStatus.Active;
        var coverage = OrderCoverage.Calculate(o.Quantity, dueAt, tasks.ToList(), now);
        var forecastAt = isActive ? coverage.ForecastAt : null;
        return new BoardOrderDto
        {
            Id = o.Id, Number = o.Number,
            OrderDate = o.OrderDate is DateTime d ? DateOnly.FromDateTime(schedule.ToLocal(d)) : null,
            Customer = o.Customer, ProductArticle = o.Product?.FullArticle, ProductName = o.Product?.Name,
            Quantity = o.Quantity, Status = o.Status, DueDate = dueDate, DueAt = dueAt,
            GoodQuantity = coverage.GoodQuantity, CoveredQuantity = coverage.CoveredQuantity,
            // Выполненный или отменённый заказ корректировки плана не требует
            ShortageQuantity = isActive ? coverage.ShortageQuantity : 0,
            LateSeconds = isActive ? coverage.LateSeconds : null,
            ForecastAt = forecastAt,
            ForecastDate = forecastAt is DateTime f ? DateOnly.FromDateTime(schedule.ToLocal(f)) : null,
            Tasks = coverage.Tasks.Select(t => new BoardOrderTaskDto
            {
                TaskId = t.TaskId, EndAt = t.EndAt, PlanPercent = t.PlanPercent, FactPercent = t.FactPercent,
                TotalPercent = t.TotalPercent, IsLate = isActive && t.LateSeconds != null
            }).ToList()
        };
    }

    private static BoardTaskFacts Facts(ShiftTask t) =>
        new(t.Status, t.SetupStartedAt, t.StartedAt, t.CompletedAt, t.ClosedAt);

    private async Task<PlanningBoardDto> BuildBoardAsync(DateTime fromUtc, DateTime toUtc, DateTime now,
                                                         PlanConflictResult conflictResult, CancellationToken ct)
    {
        var (conflicts, overdueForecasts) = conflictResult;
        var schedule = await _factoryClock.GetScheduleAsync(ct);

        // План не хранится: в EF грубый отбор по плановой дате завода с запасом,
        // точный — по рассчитанному плановому окну ниже.
        var dateFrom = DateOnly.FromDateTime(schedule.ToLocal(fromUtc)).AddDays(-2);
        var dateTo = DateOnly.FromDateTime(schedule.ToLocal(toUtc)).AddDays(1);

        var byPlan = await TasksQuery()
            .Where(t => t.PlannedDate >= dateFrom && t.PlannedDate <= dateTo)
            .ToListAsync(ct);
        var byActivity = await TasksQuery()
            .Where(TaskActivityWindow.OverlapsPeriod(fromUtc, toUtc))
            .ToListAsync(ct);
        // Просроченное выданное занимает ТПА в прогнозе, даже если его план целиком раньше окна
        var queuedIds = overdueForecasts.Where(f => f.Value.Start < toUtc && f.Value.End > fromUtc)
            .Select(f => f.Key).ToList();
        var byQueue = await TasksQuery().Where(t => queuedIds.Contains(t.Id)).ToListAsync(ct);
        var shownIds = byActivity.Concat(byQueue).Select(t => t.Id).ToHashSet();
        var candidates = byPlan.Concat(byActivity).Concat(byQueue).DistinctBy(t => t.Id).ToList();

        var forecasts = await _releaseForecast.CalculateAsync(
            candidates.Where(t => t.Status == TaskStatus.InProgress).Select(t => t.Id).ToList(), now, ct);

        var items = new List<BoardTaskDto>();
        foreach (var t in candidates)
        {
            var dto = t.ToDto(schedule);
            // План уже посчитан в ToDto (TaskPlanCalculator) — собираем его обратно, без повторного расчёта.
            var plan = new TaskPlan(t.PlannedSetupMinutes * 60L, dto.PlannedReleaseSeconds,
                                    dto.PlannedReleaseBufferSeconds, dto.PlannedEndAt);
            forecasts.TryGetValue(t.Id, out var forecast);
            var timing = PlanningBoardCalculator.Build(dto.PlannedStartAt, plan,
                Facts(t),
                forecast, now, overdueForecasts.GetValueOrDefault(t.Id));

            if (!shownIds.Contains(t.Id) && !PlanningBoardCalculator.PlanOverlaps(timing.Plan, fromUtc, toUtc))
                continue;

            items.Add(new BoardTaskDto
            {
                Task = dto,
                ProductArticle = t.Product?.FullArticle,
                Plan = timing.Plan,
                Fact = timing.Fact,
                BufferRemainingSeconds = timing.BufferRemainingSeconds,
                OverdueNotStartedSeconds = timing.OverdueNotStartedSeconds,
                SetupLagSeconds = timing.SetupLagSeconds,
                Conflicts = conflicts.Items.Where(c => c.Task.Id == t.Id || c.Other.Id == t.Id).ToList()
            });
        }

        var immIdsWithTasks = items.Select(i => i.Task.ImmId).ToHashSet();
        var imms = await _context.Imms
            .Where(i => i.IsActive || immIdsWithTasks.Contains(i.Id))
            .OrderBy(i => i.Name)
            .Select(i => new BoardImmDto { Id = i.Id, Name = i.Name, IsActive = i.IsActive })
            .ToListAsync(ct);

        var byImm = items.ToLookup(i => i.Task.ImmId);
        return new PlanningBoardDto
        {
            From = fromUtc,
            To = toUtc,
            Now = now,
            Rows = imms.Select(imm => new PlanningBoardRowDto
            {
                Imm = imm,
                Tasks = byImm[imm.Id].OrderBy(i => i.Plan.SetupStart).ThenBy(i => i.Task.Id).ToList()
            }).ToList()
        };
    }

    private IQueryable<ShiftTask> TasksQuery() => _context.ShiftTasks
        .AsNoTracking()
        .Include(t => t.Imm)
        .Include(t => t.Mold).ThenInclude(m => m.ProductType)
        .Include(t => t.Product).ThenInclude(p => p!.ProductType)
        .Include(t => t.Personnel)
        .Include(t => t.Order)
        .Include(t => t.RecipeIngredients).ThenInclude(i => i.Material)
        .Include(t => t.RecipeIngredients).ThenInclude(i => i.OriginalMaterial);
}
