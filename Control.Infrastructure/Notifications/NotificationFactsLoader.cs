using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Control.Core.Constants;
using Control.Core.Entities;
using Control.Core.Enums;
using Control.Core.Interfaces;
using Control.Core.Notifications;
using Control.Core.Policies;
using Control.Infrastructure.Data;
using Control.Shared.Settings;
using TaskStatus = Control.Core.Enums.TaskStatus;

namespace Control.Infrastructure.Notifications;

/// <summary>
/// MUN-09: читает состояние цеха для уведомлений. Только чтение; число запросов не зависит от числа заданий и
/// простоев.
/// </summary>
public sealed class NotificationFactsLoader
{
    private readonly ControlDbContext _db;
    private readonly IFactoryClock _clock;
    private readonly DowntimeSettings _downtime;

    public NotificationFactsLoader(ControlDbContext db, IFactoryClock clock, IOptions<DowntimeSettings> downtime)
    {
        _db = db;
        _clock = clock;
        _downtime = downtime.Value;
    }

    public async Task<NotificationFacts> LoadAsync(NotificationSettings settings, DateTime horizonUtc,
        CancellationToken ct) =>
        new(await TasksAsync(settings, horizonUtc, ct), await DowntimesAsync(horizonUtc, ct), await OfflineAsync(ct),
            await UnplannedRunsAsync(horizonUtc, ct));

    /// <summary>Старший смены, идущей сейчас; <c>null</c> — смены или старшего нет. День не материализуется.</summary>
    public async Task<string?> CurrentLeadIdAsync(ShiftLeadFallbackSnapshot snapshot, DateTime nowUtc,
        CancellationToken ct)
    {
        var schedule = await _clock.GetScheduleAsync(ct);
        var today = DateOnly.FromDateTime(schedule.ToLocal(nowUtc));
        var yesterday = today.AddDays(-1);

        var shifts = await _db.Shifts.AsNoTracking().ToListAsync(ct);
        var days = await _db.ShiftPlanDays.AsNoTracking()
            .Include(d => d.Items)
            .Where(d => d.ShiftDate == today || d.ShiftDate == yesterday)
            .ToListAsync(ct);

        var item = CurrentShiftPlanItem.Find(days, shifts, today, nowUtc);
        return item is null ? null : EffectiveShiftLeadResolver.Resolve(item, snapshot).Id;
    }

    private async Task<List<NotificationTaskFact>> TasksAsync(NotificationSettings settings, DateTime horizonUtc,
        CancellationToken ct)
    {
        var tasks = await _db.ShiftTasks.AsNoTracking()
            .Where(t => t.Status == TaskStatus.Issued || t.Status == TaskStatus.Setup
                        || t.Status == TaskStatus.InProgress)
            .Select(t => new
            {
                t.Id, t.ImmId, t.Status, t.PersonnelId, t.IssuedAt, t.SetupStartedAt, t.StartedAt, t.PlanQuantity,
                t.ActualQuantity, t.PlannedFullCycleSeconds, ImmName = t.Imm.Name, t.Product!.FullArticle,
                ProductName = t.Product.Name
            })
            .ToListAsync(ct);

        var planKeys = tasks
            .Where(t => t.Status == TaskStatus.InProgress && t.PlanQuantity > 0 && t.ActualQuantity >= t.PlanQuantity)
            .ToDictionary(t => t.Id, t => NotificationCaseBuilder.PlanReachedKey(t.Id, t.PlanQuantity));
        var setupKeys = tasks
            .Where(t => t.Status == TaskStatus.Setup && t.SetupStartedAt != null)
            .ToDictionary(t => t.Id, t => NotificationCaseBuilder.SetupOutputKey(t.Id, t.SetupStartedAt!.Value));

        // Момент уже известного случая берётся из его строки: циклы заново не читаются, и изменение порога
        // или набора циклов случай не меняет.
        var keys = planKeys.Values.Concat(setupKeys.Values).ToList();
        var known = (await _db.Notifications.AsNoTracking()
                .Where(n => keys.Contains(n.SourceKey))
                .Select(n => new { n.SourceKey, n.OccurredAt })
                .ToListAsync(ct))
            .GroupBy(n => n.SourceKey)
            .ToDictionary(g => g.Key, g => g.First().OccurredAt);

        // Раньше горизонта случаи отбрасываются, поэтому более старые циклы не нужны.
        var planIds = planKeys.Where(p => !known.ContainsKey(p.Value)).Select(p => p.Key).ToList();
        var planCycles = (await _db.ImmCycles.AsNoTracking()
                .Include(c => c.Mold)
                .Where(CycleOutput.CountedQuery)
                .Where(c => c.TaskId != null && planIds.Contains(c.TaskId.Value) && c.EndTime >= horizonUtc)
                .ToListAsync(ct))
            .ToLookup(c => c.TaskId!.Value);

        var setupIds = setupKeys.Where(p => !known.ContainsKey(p.Value)).Select(p => p.Key).ToList();
        var setupFrom = tasks.Where(t => setupIds.Contains(t.Id)).Min(t => t.SetupStartedAt);
        var setupCycles = (await _db.ImmCycles.AsNoTracking()
                .Where(c => c.TaskId != null && setupIds.Contains(c.TaskId.Value) && c.IsSuccessful
                            && c.EndTime != null && c.StartTime >= setupFrom)
                .Select(c => new { TaskId = c.TaskId!.Value, c.StartTime, EndTime = c.EndTime!.Value })
                .ToListAsync(ct))
            .ToLookup(c => c.TaskId);

        var threshold = TimeSpan.FromMinutes(settings.SetupOutputThresholdMinutes);

        return tasks.Select(t =>
        {
            DateTime? planReachedAt = null;
            if (planKeys.TryGetValue(t.Id, out var planKey))
            {
                planReachedAt = known.TryGetValue(planKey, out var at)
                    ? at
                    : PlanReachedMoment.Resolve(t.PlanQuantity, t.ActualQuantity, planCycles[t.Id]
                        .OrderByDescending(c => c.EndTime)
                        .Select(c => (c.EndTime!.Value, CycleOutput.Quantity(c))));
            }

            DateTime? setupOutputAt = null;
            if (setupKeys.TryGetValue(t.Id, out var setupKey))
            {
                setupOutputAt = known.TryGetValue(setupKey, out var at)
                    ? at
                    : SetupOutputSeries.ReachedAt(
                        setupCycles[t.Id].Where(c => c.StartTime >= t.SetupStartedAt)
                            .Select(c => (c.StartTime, c.EndTime)),
                        t.PlannedFullCycleSeconds, _downtime.IdleThresholdSeconds, threshold);
            }

            return new NotificationTaskFact(t.Id, t.ImmId, t.Status, t.PersonnelId, t.IssuedAt, t.SetupStartedAt,
                t.StartedAt, t.PlanQuantity, t.ActualQuantity, planReachedAt, setupOutputAt, t.ImmName,
                $"{t.FullArticle} {t.ProductName}");
        }).ToList();
    }

    private Task<List<NotificationDowntimeFact>> DowntimesAsync(DateTime horizonUtc, CancellationToken ct)
    {
        var counted = _db.ImmCycles.Where(CycleOutput.CountedQuery);

        return _db.Events.AsNoTracking()
            .Where(e => e.IsAuto && e.EventType == EventType.Downtime && e.ReasonId == null
                        && e.StartTime >= horizonUtc)
            .Select(e => new NotificationDowntimeFact(
                e.Id, e.ImmId, e.TaskId, e.Task!.PersonnelId, e.StartTime,
                e.Task != null && e.Task.PlanQuantity > 0 && e.Task.ActualQuantity >= e.Task.PlanQuantity,
                // Циклы важны только при выполненном плане: иначе простой сообщают наладчику в любом случае.
                e.Task != null && e.Task.PlanQuantity > 0 && e.Task.ActualQuantity >= e.Task.PlanQuantity
                && counted.Any(c => c.TaskId == e.TaskId && c.EndTime > e.StartTime),
                e.Imm.Name,
                e.Task == null ? null : e.Task.Product!.FullArticle + " " + e.Task.Product.Name))
            .ToListAsync(ct);
    }

    // Из истории, а не из кеша: у кеша точность выше, и после перезапуска ключ случая разошёлся бы.
    private Task<List<NotificationOfflineFact>> OfflineAsync(CancellationToken ct) =>
        _db.ImmStatusHistory.AsNoTracking()
            .Where(h => h.EndedAt == null && h.Status == ImmStatus.Offline)
            .Select(h => new NotificationOfflineFact(h.ImmId, h.ChangedAt))
            .ToListAsync(ct);

    private Task<List<NotificationUnplannedFact>> UnplannedRunsAsync(DateTime horizonUtc, CancellationToken ct) =>
        _db.UnplannedRuns.AsNoTracking()
            .Where(r => r.AssignedTaskId == null && r.StartTime >= horizonUtc)
            .Select(r => new NotificationUnplannedFact(r.Id, r.ImmId, r.StartTime, r.Imm.Name))
            .ToListAsync(ct);
}
