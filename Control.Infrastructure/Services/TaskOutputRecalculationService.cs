using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Control.Core.Entities;
using Control.Core.Enums;
using Control.Core.Exceptions;
using Control.Core.Interfaces;
using Control.Core.Policies;
using Control.Infrastructure.Data;

namespace Control.Infrastructure.Services;

public class TaskOutputRecalculationService : ITaskOutputRecalculationService
{
    private readonly ControlDbContext _context;
    private readonly ILogger<TaskOutputRecalculationService> _logger;

    public TaskOutputRecalculationService(
        ControlDbContext context, ILogger<TaskOutputRecalculationService> logger)
    {
        _context = context;
        _logger = logger;
    }

    public async Task<TaskOutputRecalculationPlan> PreviewAsync(ShiftTask task, CancellationToken ct = default)
    {
        var closures = await _context.ShiftClosures.AsNoTracking()
            .Where(c => c.State == ShiftClosureState.Closed && c.ClosedAt != null
                && c.Entries.Any(e => e.ShiftTaskId == task.Id))
            .Select(c => new { c.ShiftPlanItem.StartAtUtc, c.ShiftPlanItem.EndAtUtc, ClosedAt = c.ClosedAt!.Value })
            .ToListAsync(ct);
        // Граница факта рапорта — как при закрытии смены: min(ClosedAt, EndAtUtc).
        var windows = closures
            .Select(c => new ClosedShiftWindow(c.StartAtUtc, c.ClosedAt < c.EndAtUtc ? c.ClosedAt : c.EndAtUtc))
            .ToList();
        var cycles = await _context.ImmCycles.AsNoTracking()
            .Where(c => c.TaskId == task.Id)
            .Select(c => new TaskCycleSnapshot(c.Id, c.EndTime, c.IsSuccessful, c.Cavities))
            .ToListAsync(ct);
        return TaskOutputRecalculation.Build(cycles, windows, task.Cavities);
    }

    public async Task SaveWithRecalculationAsync(
        ShiftTask task, int previousCavities, string? userId, CancellationToken ct = default)
    {
        var previousQuantity = task.ActualQuantity;
        TaskOutputRecalculationPlan? plan = null;

        var strategy = _context.Database.CreateExecutionStrategy();
        await strategy.ExecuteAsync(async () =>
        {
            await using var transaction = await _context.Database.BeginTransactionAsync(ct);
            // Закрытие смены берёт ту же блокировку: рапорт не закроется посреди пересчёта своих циклов.
            await ShiftScheduleLock.AcquireAsync(_context, ct);
            plan = await PreviewAsync(task, ct);
            if (plan.OutputQuantity < task.DefectQuantity)
                throw new DomainException(
                    $"После пересчёта выпуск ({plan.OutputQuantity} шт.) станет меньше внесённого брака ({task.DefectQuantity} шт.)");

            var ids = plan.CycleIds;
            await _context.ImmCycles.Where(c => ids.Contains(c.Id))
                .ExecuteUpdateAsync(s => s.SetProperty(c => c.Cavities, task.Cavities), ct);

            task.ActualQuantity = plan.OutputQuantity;
            task.ActualMaterialWeightGrams =
                plan.OutputQuantity * task.PartWeightGrams + plan.SuccessfulCycles * task.RunnerWeightGrams;
            // Итог абсолютный: пишем его, даже если он совпал со значением, прочитанным до блокировки.
            var entry = _context.Entry(task);
            entry.Property(t => t.ActualQuantity).IsModified = true;
            entry.Property(t => t.ActualMaterialWeightGrams).IsModified = true;

            await _context.SaveChangesAsync(acceptAllChangesOnSuccess: false, ct);
            await transaction.CommitAsync(ct);
        });
        _context.ChangeTracker.AcceptAllChanges();

        _logger.LogInformation(
            "Пересчёт выпуска задания {TaskId}: пользователь {UserId}, гнёзда {OldCavities} → {NewCavities}, выпуск {OldQuantity} → {NewQuantity}, изменено циклов {CycleCount}",
            task.Id, userId, previousCavities, task.Cavities, previousQuantity, task.ActualQuantity, plan!.CycleIds.Count);
    }
}
