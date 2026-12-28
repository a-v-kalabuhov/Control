using Microsoft.EntityFrameworkCore;
using Control.Core.DTOs.Tasks;
using Control.Core.Entities;
using Control.Core.Enums;
using Control.Core.Exceptions;
using Control.Core.Interfaces;
using Control.Core.Policies;
using Control.Infrastructure.Data;
using TaskStatus = Control.Core.Enums.TaskStatus;

namespace Control.Infrastructure.Services;

public class SetupService : ISetupService
{
    private readonly ControlDbContext _context;
    private readonly IFactoryClock _factoryClock;

    public SetupService(ControlDbContext context, IFactoryClock factoryClock)
    {
        _context = context;
        _factoryClock = factoryClock;
    }

    public async Task<SetupSummaryDto?> GetSummaryAsync(Guid id, DateTime? completedAtUtc, CancellationToken ct = default)
    {
        var task = await _context.ShiftTasks.AsNoTracking().FirstOrDefaultAsync(t => t.Id == id, ct);
        if (task == null)
            return null;

        DateTime? until = task.Status switch
        {
            TaskStatus.Setup => AsUtc(completedAtUtc) ?? _factoryClock.UtcNow,
            TaskStatus.InProgress => task.StartedAt,
            _ => throw new DomainException("Сводка наладки доступна только в статусах «Наладка» и «В работе»")
        };

        var run = Successful(Run(await SetupCyclesAsync(id, ct), task.SetupStartedAt, until));
        var parts = run.Sum(CycleOutput.Parts);

        if (task.Status == TaskStatus.Setup)
            return new SetupSummaryDto(run.Count, parts, parts, true);

        var editable = run.Count > 0 && !await IsInClosedShiftAsync(id, run, ct);
        return new SetupSummaryDto(run.Count, parts, run.Sum(c => c.SetupGoodQuantity!.Value), editable);
    }

    public Task<bool> CompleteAsync(Guid id, DateTime? completedAtUtc, int? good, CancellationToken ct = default) =>
        ModifyAsync(id, (task, cycles) =>
        {
            var now = _factoryClock.UtcNow;
            task.CompleteSetup(AsUtc(completedAtUtc), now);
            var completedAt = task.StartedAt!.Value;

            var run = Run(cycles, task.SetupStartedAt, completedAt);
            var accepted = good ?? Successful(run).Sum(CycleOutput.Parts);
            SetupRun.DistributeGood(run, accepted);
            task.ActualQuantity += accepted;

            // Закрытые после момента завершения и ещё открытые циклы — уже производство.
            var later = cycles
                .Where(c => c.SetupGoodQuantity != null && (c.EndTime == null || c.EndTime > completedAt))
                .OrderBy(c => c.StartTime)
                .ToList();
            foreach (var cycle in later)
            {
                cycle.SetupGoodQuantity = null;
                if (cycle.EndTime != null && cycle.IsSuccessful)
                    task.ActualQuantity += CycleOutput.Parts(cycle);
            }
            // Паузы между наладкой и производством нет.
            if (later.Count > 0)
                later[0].PauseDurationMs = null;

            task.SetupDefectQuantity = SetupRun.DefectQuantity(cycles, null);
            return Task.CompletedTask;
        }, ct);

    public Task<bool> CancelAsync(Guid id, CancellationToken ct = default) =>
        ModifyAsync(id, (task, cycles) =>
        {
            task.CancelSetup();
            task.SetupDefectQuantity = SetupRun.DefectQuantity(cycles, null);
            return Task.CompletedTask;
        }, ct);

    public Task<bool> CloseAsync(Guid id, string? reason, CancellationToken ct = default) =>
        ModifyAsync(id, (task, cycles) =>
        {
            task.Close(reason);
            task.SetupDefectQuantity = SetupRun.DefectQuantity(cycles, null);
            return Task.CompletedTask;
        }, ct);

    public Task<bool> SetGoodAsync(Guid id, int good, CancellationToken ct = default) =>
        ModifyAsync(id, async (task, cycles) =>
        {
            if (task.Status != TaskStatus.InProgress)
                throw new DomainException("Число годных можно изменить только у задания в работе");

            var run = Run(cycles, task.SetupStartedAt, task.StartedAt);
            var successful = Successful(run);
            if (successful.Count == 0)
                throw new DomainException("В наладке нет деталей");
            if (await IsInClosedShiftAsync(id, successful, ct))
                throw new SetupGoodLockedException("Смена с циклами этой наладки уже закрыта, число годных изменить нельзя");

            var previous = successful.Sum(c => c.SetupGoodQuantity!.Value);
            SetupRun.DistributeGood(run, good);
            var actual = task.ActualQuantity + good - previous;
            if (actual < task.DefectQuantity)
                throw new DomainException($"Выпуск ({actual} шт.) станет меньше внесённого брака ({task.DefectQuantity} шт.)");

            task.ActualQuantity = actual;
            task.SetupDefectQuantity = SetupRun.DefectQuantity(cycles, null);
        }, ct);

    /// <summary>
    /// Изменение задания и его наладочных циклов: очередь ТПА (конвейер MQTT) → транзакция →
    /// <see cref="ShiftScheduleLock"/> (закрытие смены) → чтение и запись.
    /// </summary>
    private async Task<bool> ModifyAsync(Guid id, Func<ShiftTask, List<ImmCycle>, Task> change, CancellationToken ct)
    {
        var immId = await _context.ShiftTasks.Where(t => t.Id == id)
            .Select(t => (Guid?)t.ImmId).FirstOrDefaultAsync(ct);
        if (immId == null)
            return false;

        using var gate = await ImmCycleGate.AcquireAsync(immId.Value, ct);

        var strategy = _context.Database.CreateExecutionStrategy();
        return await strategy.ExecuteAsync(async () =>
        {
            _context.ChangeTracker.Clear(); // повтор попытки должен читать заново
            await using var transaction = await _context.Database.BeginTransactionAsync(ct);
            await ShiftScheduleLock.AcquireAsync(_context, ct);

            var task = await _context.ShiftTasks.FirstOrDefaultAsync(t => t.Id == id, ct);
            if (task == null)
                return false;

            await change(task, await SetupCyclesAsync(id, ct));

            await _context.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
            return true;
        });
    }

    private Task<List<ImmCycle>> SetupCyclesAsync(Guid taskId, CancellationToken ct) =>
        _context.ImmCycles
            .Include(c => c.Mold)
            .Where(c => c.TaskId == taskId && c.SetupGoodQuantity != null)
            .ToListAsync(ct);

    /// <summary>Закрытые циклы одной наладки: <c>EndTime</c> в <c>[start, until]</c>.</summary>
    private static List<ImmCycle> Run(IEnumerable<ImmCycle> cycles, DateTime? start, DateTime? until) =>
        cycles.Where(c => c.EndTime >= start && c.EndTime <= until).ToList();

    private static List<ImmCycle> Successful(IEnumerable<ImmCycle> cycles) =>
        cycles.Where(c => c.IsSuccessful).ToList();

    /// <summary>Хотя бы один цикл входит в факт закрытого рапорта, где у задания есть строка.</summary>
    private async Task<bool> IsInClosedShiftAsync(Guid taskId, IReadOnlyCollection<ImmCycle> cycles, CancellationToken ct)
    {
        var closures = await _context.ShiftClosures.AsNoTracking()
            .Where(c => c.State == ShiftClosureState.Closed && c.ClosedAt != null
                && c.Entries.Any(e => e.ShiftTaskId == taskId))
            .Select(c => new { c.ShiftPlanItem.StartAtUtc, c.ShiftPlanItem.EndAtUtc, ClosedAt = c.ClosedAt!.Value })
            .ToListAsync(ct);
        // Граница факта рапорта — как при закрытии смены: min(ClosedAt, EndAtUtc).
        return closures.Any(w => cycles.Any(c =>
            c.EndTime >= w.StartAtUtc && c.EndTime < (w.ClosedAt < w.EndAtUtc ? w.ClosedAt : w.EndAtUtc)));
    }

    // Время из запроса: со смещением приходит как Local, без пояса — считается UTC.
    private static DateTime? AsUtc(DateTime? value) => value switch
    {
        null => null,
        { Kind: DateTimeKind.Local } local => local.ToUniversalTime(),
        { } other => DateTime.SpecifyKind(other, DateTimeKind.Utc)
    };
}
