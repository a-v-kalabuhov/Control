using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Control.Core.Entities;
using Control.Core.Enums;
using Control.Core.Exceptions;
using Control.Core.Interfaces;
using Control.Core.Policies;
using Control.Infrastructure.Data;
using TaskStatus = Control.Core.Enums.TaskStatus;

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

    /// <summary>Окна фактов закрытых рапортов, в которых у задания есть строка.</summary>
    internal static async Task<List<ClosedShiftWindow>> LoadClosedWindowsAsync(
        ControlDbContext context, Guid taskId, CancellationToken ct)
    {
        var closures = await context.ShiftClosures.AsNoTracking()
            .Where(c => c.State == ShiftClosureState.Closed && c.ClosedAt != null
                && c.Entries.Any(e => e.ShiftTaskId == taskId))
            .Select(c => new { c.ShiftPlanItem.StartAtUtc, c.ShiftPlanItem.EndAtUtc, ClosedAt = c.ClosedAt!.Value })
            .ToListAsync(ct);
        // Граница факта рапорта — как при закрытии смены: min(ClosedAt, EndAtUtc).
        return closures
            .Select(c => new ClosedShiftWindow(c.StartAtUtc, c.ClosedAt < c.EndAtUtc ? c.ClosedAt : c.EndAtUtc))
            .ToList();
    }

    public async Task<TaskOutputRecalculationPlan> PreviewAsync(ShiftTask task, CancellationToken ct = default)
    {
        var windows = await LoadClosedWindowsAsync(_context, task.Id, ct);
        var cycles = await _context.ImmCycles.AsNoTracking()
            .Where(c => c.TaskId == task.Id)
            .Select(c => new TaskCycleSnapshot(
                c.Id, c.EndTime, c.IsSuccessful, c.Cavities, c.SetupGoodQuantity))
            .ToListAsync(ct);
        // Статус читается заново: наладку могли завершить после загрузки задания.
        var currentSetupStartedAt = await _context.ShiftTasks.AsNoTracking()
            .Where(t => t.Id == task.Id && t.Status == TaskStatus.Setup)
            .Select(t => t.SetupStartedAt)
            .FirstOrDefaultAsync(ct);
        return TaskOutputRecalculation.Build(cycles, windows, task.Cavities, currentSetupStartedAt);
    }

    public async Task SaveWithRecalculationAsync(
        ShiftTask task, int previousCavities, string? userId, CancellationToken ct = default)
    {
        var previousQuantity = task.ActualQuantity;
        TaskOutputRecalculationPlan? plan = null;

        // Те же счётчики пишет конвейер MQTT: порядок захвата, как в SetupService, —
        // ImmCycleGate → транзакция → ShiftScheduleLock. Всё записываемое читается уже внутри.
        using var gate = await ImmCycleGate.AcquireAsync(task.ImmId, ct);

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
                .ExecuteUpdateAsync(s => s
                    .SetProperty(c => c.Cavities, task.Cavities)
                    // Годных не больше новой гнёздности; у производственных циклов остаётся null.
                    .SetProperty(c => c.SetupGoodQuantity,
                        c => c.SetupGoodQuantity > task.Cavities ? task.Cavities : c.SetupGoodQuantity), ct);

            task.ActualQuantity = plan.OutputQuantity;
            task.ActualMaterialWeightGrams =
                plan.PartsQuantity * task.PartWeightGrams + plan.SuccessfulCycles * task.RunnerWeightGrams;
            task.SetupDefectQuantity = plan.SetupDefectQuantity;
            // Итог абсолютный: пишем его, даже если он совпал со значением, прочитанным до блокировки.
            var entry = _context.Entry(task);
            entry.Property(t => t.ActualQuantity).IsModified = true;
            entry.Property(t => t.ActualMaterialWeightGrams).IsModified = true;
            entry.Property(t => t.SetupDefectQuantity).IsModified = true;

            await _context.SaveChangesAsync(acceptAllChangesOnSuccess: false, ct);
            await transaction.CommitAsync(ct);
        });
        _context.ChangeTracker.AcceptAllChanges();

        _logger.LogInformation(
            "Пересчёт выпуска задания {TaskId}: пользователь {UserId}, гнёзда {OldCavities} → {NewCavities}, выпуск {OldQuantity} → {NewQuantity}, изменено циклов {CycleCount}",
            task.Id, userId, previousCavities, task.Cavities, previousQuantity, task.ActualQuantity, plan!.CycleIds.Count);
    }
}
