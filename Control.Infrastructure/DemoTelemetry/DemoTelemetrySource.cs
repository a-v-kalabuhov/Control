using Control.Core.Enums;
using Control.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using EntityTaskStatus = Control.Core.Enums.TaskStatus;

namespace Control.Infrastructure.DemoTelemetry;

/// <summary>Что эмулятор читает из БД. Только чтение.</summary>
public interface IDemoTelemetrySource
{
    /// <summary>Все активные ТПА с их выполняющимся заданием.</summary>
    Task<IReadOnlyList<DemoImmSnapshot>> ReadAsync(CancellationToken ct);

    /// <summary>Последний по <c>StartTime</c> цикл ТПА.</summary>
    Task<DemoStoredCycle?> ReadLastCycleAsync(Guid immId, CancellationToken ct);
}

public sealed class DemoTelemetrySource(IServiceScopeFactory scopes) : IDemoTelemetrySource
{
    public async Task<IReadOnlyList<DemoImmSnapshot>> ReadAsync(CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ControlDbContext>();

        var immIds = await db.Imms.AsNoTracking()
            .Where(i => i.IsActive)
            .Select(i => i.Id)
            .ToListAsync(ct);

        // Одновременно выполняется не больше одного задания на ТПА (UX_ShiftTasks_ImmId_Active).
        var tasks = await db.ShiftTasks.AsNoTracking()
            .Where(t => t.Status == EntityTaskStatus.Setup || t.Status == EntityTaskStatus.InProgress)
            .Select(t => new
            {
                t.ImmId,
                Snapshot = new DemoTaskSnapshot(t.Id, t.Status, t.WorkMode, t.PlanQuantity, t.ActualQuantity,
                    t.Cavities, t.PlannedFullCycleSeconds, t.PlannedInjectionCycleSeconds)
            })
            .ToDictionaryAsync(t => t.ImmId, t => t.Snapshot, ct);

        var stopped = await db.Events.AsNoTracking()
            .Where(e => e.EventType == EventType.Downtime && !e.IsAuto && e.EndTime == null)
            .Select(e => e.ImmId)
            .ToListAsync(ct);
        var stoppedIds = stopped.ToHashSet();

        return immIds
            .Select(id => new DemoImmSnapshot(id, tasks.GetValueOrDefault(id), stoppedIds.Contains(id)))
            .ToList();
    }

    public async Task<DemoStoredCycle?> ReadLastCycleAsync(Guid immId, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ControlDbContext>();

        return await db.ImmCycles.AsNoTracking()
            .Where(c => c.ImmId == immId)
            .OrderByDescending(c => c.StartTime)
            .Select(c => new DemoStoredCycle(c.CycleNumber, c.StartTime, c.EndTime, c.TaskId, c.Cavities))
            .FirstOrDefaultAsync(ct);
    }
}
