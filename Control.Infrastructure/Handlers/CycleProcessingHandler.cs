using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Control.Core.Constants;
using Control.Core.Entities;
using EntityTaskStatus = Control.Core.Enums.TaskStatus;
using Control.Core.Enums;
using Control.Core.Interfaces;
using Control.Core.DTOs.Mqtt;
using Control.Core.Policies;
using Control.Infrastructure.Data;
using Control.Infrastructure.Services;
using Control.Shared.Settings;
using SystemTask = System.Threading.Tasks.Task;

namespace Control.Infrastructure.Handlers;

/// <summary>
/// Оркестратор обработки циклов (контракт v2): открывает ImmCycle по currentCycle,
/// закрывает по lastCycle. Идентичность цикла — пара (CycleNumber, StartTime), не
/// один номер (счётчик коннектора легитимно обнуляется между сериями без разрыва связи).
/// </summary>
public class CycleProcessingHandler : ICycleProcessingHandler
{
    private readonly ControlDbContext _db;
    private readonly ICycleTracker _tracker;
    private readonly IEnumerable<ICycleHandler> _handlers;
    private readonly ILogger<CycleProcessingHandler> _logger;
    private readonly DowntimeSettings _downtime;

    public CycleProcessingHandler(
        ControlDbContext db,
        ICycleTracker tracker,
        IEnumerable<ICycleHandler> handlers,
        ILogger<CycleProcessingHandler> logger,
        IOptions<DowntimeSettings> downtime)
    {
        _db = db;
        _tracker = tracker;
        _handlers = handlers;
        _logger = logger;
        _downtime = downtime.Value;
    }

    public async SystemTask ProcessAsync(MqttProcessingContext context, CancellationToken ct = default)
    {
        var data = context.Data;
        var device = context.Device;
        if (data is null || device is null)
            return;

        var currentMode = ImmMode.Normalize(data.Mode);
        var immId = device.Id;

        // BL-21: завершение, отмена и закрытие наладки не должны пройти между чтением задания и записью цикла.
        using var gate = await ImmCycleGate.AcquireAsync(immId, ct);

        var activeTask = await _db.ShiftTasks
            .Include(t => t.Mold)
            .FirstOrDefaultAsync(
                t => t.ImmId == immId
                  && (t.Status == EntityTaskStatus.Setup || t.Status == EntityTaskStatus.InProgress),
                ct);
        // Контекст общий на всё сообщение: если задание уже отслеживалось, запрос вернул бы старую копию.
        if (activeTask is not null)
            await _db.Entry(activeTask).ReloadAsync(ct);

        var taskStatus = ActiveTaskStatusMap.From(activeTask?.Status);
        var shouldProcess = CycleProcessingPolicy.ShouldProcessCycle(currentMode, taskStatus);

        var state = _tracker.Get(immId);

        // 1. Закрыть строку по lastCycle (или создать+закрыть, если старт не видели).
        // Уже отслеживаемый открытый цикл обязан быть закрыт, даже если текущее сообщение
        // пришло в Alarm/без активного задания.
        if (data.LastCycle is { } last)
        {
            ImmCycle? row = null;
            if (state is { OpenCycleId: { } openId } &&
                state.OpenCycleNumber == last.Number && state.OpenCycleStartTime == last.StartTime)
            {
                row = await _db.ImmCycles.FindAsync([openId], ct);
            }

            row ??= await _db.ImmCycles.FirstOrDefaultAsync(
                c => c.ImmId == immId && c.CycleNumber == last.Number && c.StartTime == last.StartTime, ct);
            if (row is not null)
                await _db.Entry(row).ReloadAsync(ct); // та же причина, что у задания

            // Создание новой строки на закрытии (внезапный lastCycle без ранее увиденного
            // currentCycle) гейтится политикой так же, как открытие — нет задания без
            // auto не должно заводить циклы. Финализация УЖЕ существующей строки — нет: она
            // обязана закрыться независимо от текущего режима/задания (см. комментарий выше).
            if (row is null && !shouldProcess)
            {
                // ничего не делать: ни строки, ни ICycleHandler'ов, ни изменений трекера.
            }
            else if (row is null || row.EndTime is null)
            {
                var isNewRow = row is null;
                if (row is null)
                {
                    row = new ImmCycle
                    {
                        ImmId = immId,
                        TaskId = activeTask?.Id,
                        MoldId = activeTask?.MoldId,
                        StartTime = last.StartTime,
                        CycleNumber = last.Number,
                        Cavities = activeTask?.Cavities ?? 0,
                        SetupGoodQuantity = SetupGoodFor(activeTask),
                        PauseDurationMs = await ResolvePauseAsync(immId, last.StartTime, IsSetup(activeTask), ct)
                    };
                }

                row.EndTime = last.EndTime;
                row.InjectionStartTime ??= last.InjectionStartTime;
                row.Cushion = last.Cushion;
                row.DurationSeconds = (int)Math.Round((last.EndTime - row.StartTime).TotalSeconds);
                row.InjectionDurationMs = row.InjectionStartTime.HasValue
                    ? (int)(last.EndTime - row.InjectionStartTime.Value).TotalMilliseconds
                    : null;
                row.IsSuccessful = currentMode != ImmMode.Alarm;

                if (isNewRow)
                    _db.ImmCycles.Add(row);

                await _db.SaveChangesAsync(ct); // СТАДИЯ 1 — цикл долговечен

                if (state?.OpenCycleId == row.Id)
                    _tracker.Set(immId, new CycleState(null, null, null));

                // endedByCounter всегда true под контрактом v2 — цикл закрывается только по lastCycle
                // от коннектора, старой развилки "закрыт счётчиком vs закрыт сменой режима" больше нет.
                var completed = new CompletedCycle(row, activeTask, currentMode, true);
                foreach (var handler in _handlers) // СТАДИЯ 2
                {
                    try
                    {
                        await handler.HandleAsync(completed, ct);
                    }
                    catch (Exception ex)
                    {
                        _logger.LogError(ex,
                            "Cycle handler {Handler} failed for IMM {ImmId} (cycle {CycleId})",
                            handler.GetType().Name, immId, row.Id);
                    }
                }

                _logger.LogDebug("IMM {ImmId}: cycle {Number}/{StartTime:O} closed — duration {Duration}s, successful={Success}",
                    immId, row.CycleNumber, row.StartTime, row.DurationSeconds, row.IsSuccessful);
            }
            // else: row.EndTime уже заполнен — повторная публикация lastCycle, дедупликация
        }

        // 2-4. Открыть новую строку по currentCycle, если пара (Number, StartTime) новая.
        // Выполняется ПОСЛЕ закрытия по lastCycle: пауза нового цикла считается от конца только
        // что закрытого (сообщение может нести lastCycle=N-1 и currentCycle=N одновременно).
        // Открытие гейтится политикой (нет задания без auto не должно заводить новых
        // циклов) — закрытие выше НЕ гейтится.
        state = _tracker.Get(immId); // закрытие выше могло сбросить трекер
        if (shouldProcess && data.CurrentCycle is { } current &&
            (state?.OpenCycleNumber != current.Number || state?.OpenCycleStartTime != current.StartTime))
        {
            var existing = await _db.ImmCycles.FirstOrDefaultAsync(
                c => c.ImmId == immId && c.CycleNumber == current.Number && c.StartTime == current.StartTime, ct);

            if (existing is null)
            {
                var cavities = activeTask?.Cavities ?? 0;
                var pauseMs = await ResolvePauseAsync(immId, current.StartTime, IsSetup(activeTask), ct);
                var opened = new ImmCycle
                {
                    ImmId = immId,
                    TaskId = activeTask?.Id,
                    MoldId = activeTask?.MoldId,
                    StartTime = current.StartTime,
                    EndTime = null,
                    CycleNumber = current.Number,
                    InjectionStartTime = current.InjectionStartTime,
                    Cavities = cavities,
                    SetupGoodQuantity = SetupGoodFor(activeTask),
                    PauseDurationMs = pauseMs,
                    IsSuccessful = true // временно — уточняется при закрытии
                };
                _db.ImmCycles.Add(opened);
                await _db.SaveChangesAsync(ct);
                existing = opened;
                _logger.LogDebug("IMM {ImmId}: cycle {Number}/{StartTime:O} opened", immId, current.Number, current.StartTime);
            }

            state = new CycleState(current.Number, current.StartTime, existing.Id);
            _tracker.Set(immId, state);
        }

        // Вне производства и наладки (нет задания без auto) трекер не должен
        // держать псевдо-открытый цикл — закрытие выше (если было) уже сбросило его точечно.
        if (!shouldProcess)
            _tracker.Set(immId, new CycleState(null, null, null));
    }

    private static bool IsSetup(ShiftTask? task) => task?.Status == EntityTaskStatus.Setup;

    /// Наладочный цикл помечается нулём годных: сколько годных, наладчик укажет при завершении (BL-21).
    private static int? SetupGoodFor(ShiftTask? task) => IsSetup(task) ? 0 : null;

    /// <summary>
    /// Пауза перед циклом, начинающимся в <paramref name="startUtc"/> (ADR-0017). Предыдущий —
    /// последний по <c>StartTime</c> цикл этого ТПА (индекс <c>(ImmId, StartTime)</c>), независимо
    /// от задания; если он ещё открыт — пауза неизвестна (<c>null</c>). «Чужой» статус — интервал
    /// истории, пересекающий паузу. У первого производственного цикла после наладочного паузы нет.
    /// </summary>
    private async System.Threading.Tasks.Task<int?> ResolvePauseAsync(Guid immId, DateTime startUtc, bool isSetup, CancellationToken ct)
    {
        var previous = await _db.ImmCycles
            .Where(c => c.ImmId == immId && c.StartTime < startUtc)
            .OrderByDescending(c => c.StartTime)
            .Select(c => new { c.EndTime, c.SetupGoodQuantity })
            .FirstOrDefaultAsync(ct);
        if (previous?.EndTime is not DateTime prev)
            return null; // предыдущего цикла нет или он ещё открыт
        if (!isSetup && previous.SetupGoodQuantity != null)
            return null; // между наладкой и производством паузы нет

        // Дешёвая проверка без запроса истории статусов.
        if (CyclePause.Resolve(prev, startUtc, false, _downtime.IdleThresholdSeconds) is null)
            return null;

        var foreignStatus = await _db.ImmStatusHistory.AnyAsync(h =>
            h.ImmId == immId
            && h.Status != ImmStatus.Auto && h.Status != ImmStatus.Offline // = !CyclePause.IsPauseStatus
            && h.ChangedAt < startUtc
            && (h.EndedAt == null || h.EndedAt > prev), ct);

        return foreignStatus ? null : CyclePause.Resolve(prev, startUtc, false, _downtime.IdleThresholdSeconds);
    }
}
