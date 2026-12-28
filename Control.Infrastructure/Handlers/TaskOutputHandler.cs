using Microsoft.EntityFrameworkCore;
using Control.Core.DTOs.Mqtt;
using Control.Core.Entities;
using Control.Core.Enums;
using Control.Core.Interfaces;
using Control.Core.Policies;
using Control.Infrastructure.Data;
using EntityTaskStatus = Control.Core.Enums.TaskStatus;
using SystemTask = System.Threading.Tasks.Task;

namespace Control.Infrastructure.Handlers;

/// <summary>
/// Стадия 2: учёт выпуска и материала активного InProgress-задания по завершённому циклу.
/// Правила — CycleProcessingPolicy.ShouldCountOutput (InProgress + нет простоя;
/// в автомате дополнительно mode == auto, в полуавтомате это условие снято).
/// Наладочный цикл (BL-21) даёт только расход и наладочный брак — по своему TaskId.
/// </summary>
public class TaskOutputHandler : ICycleHandler
{
    private readonly ControlDbContext _db;

    public TaskOutputHandler(ControlDbContext db)
    {
        _db = db;
    }

    public async SystemTask HandleAsync(CompletedCycle completed, CancellationToken ct = default)
    {
        var task = completed.ActiveTask;
        var cycle = completed.Cycle;
        if (!cycle.IsSuccessful)
            return;

        if (cycle.SetupGoodQuantity is int setupGood)
        {
            await HandleSetupCycleAsync(task, cycle, setupGood, ct);
            return;
        }

        if (task is null)
            return;

        var taskStatus = ActiveTaskStatusMap.From(task.Status);
        bool hasOpenDowntime = await _db.Events.AnyAsync(
            e => e.ImmId == cycle.ImmId
              && e.EventType == Core.Enums.EventType.Downtime
              && e.EndTime == null, ct);

        if (!CycleProcessingPolicy.ShouldCountOutput(completed.Mode, taskStatus, hasOpenDowntime, task.WorkMode, completed.EndedByCounter))
            return;

        task.ActualQuantity += cycle.Cavities;
        task.ActualMaterialWeightGrams += Material(task, cycle);

        await _db.SaveChangesAsync(ct);
    }

    /// Задание берётся по cycle.TaskId: наладку могли отменить до закрытия цикла, и активного уже нет
    /// (или это другое задание). Расход начисляется без условий простоя и режима.
    private async SystemTask HandleSetupCycleAsync(ShiftTask? activeTask, ImmCycle cycle, int setupGood, CancellationToken ct)
    {
        var task = activeTask is not null && activeTask.Id == cycle.TaskId ? activeTask : null;
        if (task is null)
        {
            task = await _db.ShiftTasks.FirstOrDefaultAsync(t => t.Id == cycle.TaskId, ct);
            if (task is null)
                return;
            await _db.Entry(task).ReloadAsync(ct); // в трекере могла остаться старая копия
        }

        task.ActualMaterialWeightGrams += Material(task, cycle);

        // Циклы текущей наладки оценит её завершение или отмена; остальные — сразу брак.
        var inCurrentRun = task.Status == EntityTaskStatus.Setup && cycle.EndTime >= task.SetupStartedAt;
        if (!inCurrentRun)
            task.SetupDefectQuantity += cycle.Cavities - setupGood;

        await _db.SaveChangesAsync(ct);
    }

    private static decimal Material(ShiftTask task, ImmCycle cycle) =>
        cycle.Cavities * task.PartWeightGrams + task.RunnerWeightGrams;
}
