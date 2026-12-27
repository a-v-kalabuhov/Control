using Microsoft.EntityFrameworkCore;
using Control.Core.DTOs.Planning;
using Control.Core.Interfaces;
using Control.Core.Policies;
using Control.Infrastructure.Data;
using TaskStatus = Control.Core.Enums.TaskStatus;

namespace Control.Infrastructure.Services;

public class PlanConflictService : IPlanConflictService
{
    private readonly ControlDbContext _context;
    private readonly IFactoryClock _factoryClock;
    private readonly IReleaseForecastService _releaseForecast;
    private readonly IPlanningDefaultsService _planningDefaults;

    public PlanConflictService(ControlDbContext context, IFactoryClock factoryClock,
                               IReleaseForecastService releaseForecast, IPlanningDefaultsService planningDefaults)
    {
        _context = context;
        _factoryClock = factoryClock;
        _releaseForecast = releaseForecast;
        _planningDefaults = planningDefaults;
    }

    public async Task<PlanConflictResult> GetAllAsync(DateTime nowUtc, CancellationToken ct = default)
    {
        var tasks = await _context.ShiftTasks
            .AsNoTracking()
            .Include(t => t.Imm)
            .Include(t => t.Mold)
            .Include(t => t.Product)
            .Where(t => OpenTaskStatuses.All.Contains(t.Status))
            .ToListAsync(ct);

        var schedule = await _factoryClock.GetScheduleAsync(ct);
        var defaults = await _planningDefaults.GetAsync(ct);
        var forecasts = await _releaseForecast.CalculateAsync(
            tasks.Where(t => t.Status == TaskStatus.InProgress).Select(t => t.Id).ToList(), nowUtc, ct);

        var refs = new Dictionary<Guid, ConflictTaskRefDto>(tasks.Count);
        var inputs = new List<ConflictTaskInput>(tasks.Count);
        var overdue = new List<QueuedTask>();
        var running = new List<RunningOccupancy>();
        foreach (var t in tasks)
        {
            var plannedStart = schedule.PlannedStartUtc(t.PlannedDate, t.PlannedSetupStartTime);
            var plan = TaskPlanCalculator.Calculate(plannedStart, t.PlannedSetupMinutes, t.PlanQuantity,
                t.Cavities, t.PlannedFullCycleSeconds, t.ReleaseBufferFixedMinutes, t.ReleaseBufferPercent);
            if (TaskOccupancy.IsOverdueIssued(t.Status, plannedStart, nowUtc))
            {
                overdue.Add(new QueuedTask(t.Id, t.ImmId, t.MoldId, plannedStart, plan));
            }
            else
            {
                forecasts.TryGetValue(t.Id, out var forecast);
                var segments = TaskOccupancy.Build(plannedStart, plan, new OccupancyFacts(t.Status, t.SetupStartedAt),
                                                   forecast, nowUtc);
                inputs.Add(new ConflictTaskInput(t.Id, t.ImmId, t.MoldId, segments));
                if (segments.FirstOrDefault(s => s.Kind == OccupancyKind.Forecast) is { } releaseForecast)
                    running.Add(new RunningOccupancy(t.ImmId, t.MoldId, releaseForecast.End));
            }
            refs[t.Id] = new ConflictTaskRefDto
            {
                Id = t.Id, Status = t.Status, ImmId = t.ImmId, ImmName = t.Imm?.Name, MoldId = t.MoldId,
                MoldName = t.Mold.Name, ProductArticle = t.Product?.FullArticle, PlannedStartAt = plannedStart
            };
        }

        // Места в очереди зависят от всех идущих и просроченных заданий — считаются после общего прохода
        var queue = OverdueQueue.Build(overdue, running, nowUtc);
        foreach (var t in overdue)
            if (queue.TryGetValue(t.TaskId, out var queued))
                inputs.Add(new ConflictTaskInput(t.TaskId, t.ImmId, t.MoldId, new[] { queued }, Queued: true));

        var conflicts = PlanConflictDetector.Detect(inputs, TimeSpan.FromMinutes(defaults.ConflictThresholdMinutes));
        var items = conflicts.Select(c => new PlanConflictDto
        {
            Kind = c.Kind, Resource = c.Resource, Task = refs[c.TaskId], Other = refs[c.OtherTaskId],
            OverlapStart = c.OverlapStart, OverlapEnd = c.OverlapEnd, OverlapSeconds = c.OverlapSeconds
        }).ToList();

        var dto = new PlanConflictsDto
        {
            Now = nowUtc,
            ThresholdMinutes = defaults.ConflictThresholdMinutes,
            PlanCount = items.Count(i => i.Kind == ConflictKind.Plan),
            DeviationCount = items.Count(i => i.Kind == ConflictKind.Deviation),
            TaskCount = items.SelectMany(i => new[] { i.Task.Id, i.Other.Id }).Distinct().Count(),
            Items = items
        };
        return new PlanConflictResult(dto, queue);
    }
}
