using System.Collections.Concurrent;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Control.Core.Cache;
using Control.Core.Constants;
using Control.Core.Entities;
using Control.Core.Enums;
using Control.Core.Interfaces;
using Control.Core.Policies;
using Control.Infrastructure.Data;
using Control.Shared.Settings;
using EntityTaskStatus = Control.Core.Enums.TaskStatus;
using Task = System.Threading.Tasks.Task;

namespace Control.Infrastructure.Services;

/// <inheritdoc cref="IAutoDowntimeService"/>
public class AutoDowntimeService : IAutoDowntimeService
{
    // Конвейер MQTT и фоновый воркер проверяют один ТПА независимо; без блокировки оба могли бы
    // не увидеть открытого простоя и создать два. API — единственный экземпляр, межпроцессная не нужна.
    private static readonly ConcurrentDictionary<Guid, SemaphoreSlim> Gates = new();

    private readonly ControlDbContext _db;
    private readonly IImmStatusCache _statusCache;
    private readonly DowntimeSettings _settings;
    private readonly ILogger<AutoDowntimeService> _logger;

    public AutoDowntimeService(ControlDbContext db, IImmStatusCache statusCache,
        IOptions<DowntimeSettings> settings, ILogger<AutoDowntimeService> logger)
    {
        _db = db;
        _statusCache = statusCache;
        _settings = settings.Value;
        _logger = logger;
    }

    public async Task EvaluateAsync(Guid immId, CancellationToken ct = default)
    {
        var gate = Gates.GetOrAdd(immId, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(ct);
        try
        {
            // Статус читается уже под блокировкой: снимок, взятый раньше, мог устареть.
            if (_statusCache.GetEntry(immId) is { } entry)
                await EvaluateCoreAsync(entry, ct);
        }
        finally
        {
            gate.Release();
        }
    }

    private async Task EvaluateCoreAsync(ImmStatusEntry entry, CancellationToken ct)
    {
        var task = await _db.ShiftTasks
            .Where(t => t.ImmId == entry.ImmId
                     && (t.Status == EntityTaskStatus.Setup || t.Status == EntityTaskStatus.InProgress))
            .Select(t => new { t.Id, t.Status, t.StartedAt })
            .FirstOrDefaultAsync(ct);
        var taskStatus = ActiveTaskStatusMap.From(task?.Status);

        var open = await _db.Events
            .Where(e => e.ImmId == entry.ImmId && e.EventType == EventType.Downtime && e.EndTime == null)
            .ToListAsync(ct);
        var openAuto = open.FirstOrDefault(e => e.IsAuto);

        var canOpen = taskStatus == ActiveTaskStatus.InProgress && open.Count == 0
            && entry.Status != ImmStatus.Auto && entry.Status != ImmStatus.Offline;

        var outcome = DowntimeDecision.Evaluate(
            entry.Status, entry.SinceUtc, DateTime.UtcNow,
            taskStatus, task?.StartedAt,
            hasOpenAutoDowntime: openAuto is not null,
            hasOpenManualDowntime: open.Count > 0 && openAuto is null,
            thresholdSeconds: _settings.IdleThresholdSeconds,
            stopSinceUtc: canOpen ? await ResolveStopSinceAsync(entry, ct) : null);

        if (outcome.Action == DowntimeAction.Open)
        {
            _db.Events.Add(new Event
            {
                ImmId = entry.ImmId,
                EventType = EventType.Downtime,
                TaskId = task?.Id,
                StartTime = outcome.At,
                EndTime = null,
                ReasonId = null,
                IsAuto = true
            });
            await _db.SaveChangesAsync(ct);
            _logger.LogInformation("IMM {ImmId}: авто-простой открыт с {Start}", entry.ImmId, outcome.At);
        }
        else if (outcome.Action == DowntimeAction.Close && openAuto is not null)
        {
            openAuto.EndTime = outcome.At;
            await _db.SaveChangesAsync(ct);
            _logger.LogInformation("IMM {ImmId}: авто-простой закрыт в {End}", entry.ImmId, outcome.At);
        }
    }

    /// <summary>
    /// Начало остановки (ADR-0042): обычно — смена статуса, а если последний цикл ТПА прерван
    /// (закрыт неуспешным) и с тех пор не было ни работы, ни обрыва связи — начало этого цикла.
    /// Не раньше конца предыдущего простоя: записи журнала не пересекаются.
    /// </summary>
    private async Task<DateTime> ResolveStopSinceAsync(ImmStatusEntry entry, CancellationToken ct)
    {
        var stopSince = entry.SinceUtc;

        var last = await _db.ImmCycles
            .Where(c => c.ImmId == entry.ImmId)
            .OrderByDescending(c => c.StartTime)
            .Select(c => new { c.StartTime, c.EndTime, c.IsSuccessful })
            .FirstOrDefaultAsync(ct);
        if (last is { IsSuccessful: false, EndTime: { } interruptedAt } && last.StartTime < stopSince)
        {
            var resumed = await _db.ImmStatusHistory.AnyAsync(h => h.ImmId == entry.ImmId
                && h.ChangedAt > interruptedAt
                && (h.Status == ImmStatus.Auto || h.Status == ImmStatus.Offline), ct);
            if (!resumed) stopSince = last.StartTime;
        }

        var previousEnd = await _db.Events
            .Where(e => e.ImmId == entry.ImmId && e.EventType == EventType.Downtime && e.EndTime != null)
            .MaxAsync(e => e.EndTime, ct);
        return previousEnd is { } end && end > stopSince ? end : stopSince;
    }
}
