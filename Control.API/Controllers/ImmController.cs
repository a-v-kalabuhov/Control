using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Control.Core.Constants;
using Control.Core.DTOs.Imm;
using Control.Core.DTOs.Mold;
using Control.Core.Entities;
using Control.Core.Interfaces;
using Control.Core.Policies;
using Control.Infrastructure.Data;
using Control.Infrastructure.Services;
using Control.Shared.Constants;
using Control.Shared.Settings;

namespace Control.API.Controllers;

[ApiController]
[Route("api/[controller]")]
[Authorize]
public class ImmController : ControllerBase
{
    private readonly ControlDbContext _context;
    private readonly IImmStatusCache _statusCache;
    private readonly IImmCache _immCache;
    private readonly DowntimeSettings _downtime;
    private readonly ITemplateCache _templateCache;
    private readonly TelemetryDashboardSettings _telemetryDashboard;
    private readonly IEffectiveStatusHistoryService _effectiveStatusHistory;
    private readonly IReleaseForecastService _releaseForecast;
    private readonly ITelemetryStreamResolver _streamResolver;
    private readonly ILogger<ImmController> _logger;

    public ImmController(ControlDbContext context, IImmStatusCache statusCache, IImmCache immCache,
        IOptions<DowntimeSettings> downtime, ITemplateCache templateCache,
        IOptions<TelemetryDashboardSettings> telemetryDashboard,
        IEffectiveStatusHistoryService effectiveStatusHistory, IReleaseForecastService releaseForecast,
        ITelemetryStreamResolver streamResolver, ILogger<ImmController> logger)
    {
        _context = context;
        _statusCache = statusCache;
        _immCache = immCache;
        _downtime = downtime.Value;
        _templateCache = templateCache;
        _telemetryDashboard = telemetryDashboard.Value;
        _effectiveStatusHistory = effectiveStatusHistory;
        _releaseForecast = releaseForecast;
        _streamResolver = streamResolver;
        _logger = logger;
    }

    /// <summary>
    /// Список всех ТПА (IMM)
    /// </summary>
    [HttpGet]
    [Authorize(Roles = $"{Roles.Admin},{Roles.Manager},{Roles.Adjuster},{Roles.Observer},{Roles.Emulator},{Roles.Operator}")]
    public async Task<ActionResult<IEnumerable<ImmDto>>> GetImmList([FromQuery] bool? isActive = null)
    {
        var query = _context.Imms
            .Include(i => i.Template)
            .AsQueryable();

        if (isActive.HasValue)
            query = query.Where(i => i.IsActive == isActive.Value);

        var imms = await query
            .Select(i => new ImmDto
            {
                Id = i.Id,
                Name = i.Name,
                InventoryNumber = i.InventoryNumber,
                ConnectorAlias = i.ConnectorAlias,
                TemplateId = i.TemplateId,
                Manufacturer = i.Template.Manufacturer,
                Model = i.Template.Model,
                IsActive = i.IsActive,
                CreatedAt = i.CreatedAt,
                CommissioningDate = i.CommissioningDate,
                CurrentTaskId = i.ShiftTasks
                    .Where(t => t.Status == Core.Enums.TaskStatus.InProgress || t.Status == Core.Enums.TaskStatus.Setup)
                    .Select(t => (Guid?)t.Id)
                    .FirstOrDefault(),
                CurrentMoldName = i.ShiftTasks
                    .Where(t => t.Status == Core.Enums.TaskStatus.InProgress || t.Status == Core.Enums.TaskStatus.Setup)
                    .Select(t => t.Mold.Name)
                    .FirstOrDefault(),
                CurrentProductArticle = i.ShiftTasks
                    .Where(t => t.Status == Core.Enums.TaskStatus.InProgress || t.Status == Core.Enums.TaskStatus.Setup)
                    .Select(t => t.Product!.FullArticle)
                    .FirstOrDefault(),
                PersonnelName = i.ShiftTasks
                    .Where(t => t.Status == Core.Enums.TaskStatus.InProgress || t.Status == Core.Enums.TaskStatus.Setup)
                    .Select(t => t.Personnel != null ? t.Personnel.FullName : null)
                    .FirstOrDefault(),
                PlanQuantity = i.ShiftTasks
                    .Where(t => t.Status == Core.Enums.TaskStatus.InProgress || t.Status == Core.Enums.TaskStatus.Setup)
                    .Select(t => (int?)t.PlanQuantity)
                    .FirstOrDefault(),
                ActualQuantity = i.ShiftTasks
                    .Where(t => t.Status == Core.Enums.TaskStatus.InProgress || t.Status == Core.Enums.TaskStatus.Setup)
                    .Select(t => (int?)t.ActualQuantity)
                    .FirstOrDefault(),
                TaskStartedAt = i.ShiftTasks
                    .Where(t => t.Status == Core.Enums.TaskStatus.InProgress || t.Status == Core.Enums.TaskStatus.Setup)
                    .Select(t => t.StartedAt)
                    .FirstOrDefault()
            })
            .ToListAsync();

        var currentTaskIds = imms
            .Where(i => i.CurrentTaskId.HasValue)
            .Select(i => i.CurrentTaskId!.Value)
            .ToList();

        if (currentTaskIds.Count > 0)
        {
            var cycleStats = await _context.ImmCycles
                .Where(c => c.TaskId.HasValue && currentTaskIds.Contains(c.TaskId.Value))
                .GroupBy(c => c.TaskId!.Value)
                .Select(g => new
                {
                    TaskId = g.Key,
                    Count = g.Count(),
                    // Открытые (EndTime = null, DurationSeconds = 0) и прерванные циклы в среднее не входят (ADR-0041),
                    // наладочные — тоже (BL-21)
                    AvgDuration = g.Where(c => c.IsSuccessful && c.EndTime != null && c.SetupGoodQuantity == null)
                        .Average(c => (double?)c.DurationSeconds) ?? 0
                })
                .ToListAsync();

            var now = DateTime.UtcNow;
            // Прогноз выпуска (BL-32) — общий с план-графиком цеха (PZP-07a)
            var forecasts = await _releaseForecast.CalculateAsync(currentTaskIds, now);

            foreach (var dto in imms.Where(d => d.CurrentTaskId.HasValue))
            {
                var taskId = dto.CurrentTaskId!.Value;
                var stats = cycleStats.FirstOrDefault(s => s.TaskId == taskId);
                if (stats != null)
                {
                    dto.CycleCount = stats.Count;
                    dto.AvgCycleTime = (decimal)stats.AvgDuration;
                }

                if (forecasts.TryGetValue(taskId, out var forecast))
                {
                    dto.ReleaseRatePerHour = forecast.RatePerHour;
                    dto.ReleaseForecastAt = forecast.ForecastAt;
                }
            }
        }

        // PZP-06: у ТПА без активного задания счётчик циклов на карточке считаем по
        // сиротам-циклам текущего открытого эпизода «работы без задания» (UnplannedRun,
        // PZP-04) — то же окно деривации, что UnplannedRunController.ComputeAggregatesAsync.
        var noTaskImmIds = imms.Where(i => !i.CurrentTaskId.HasValue).Select(i => i.Id).ToList();
        if (noTaskImmIds.Count > 0)
        {
            var openRuns = await _context.UnplannedRuns
                .Where(r => r.ClosedAt == null && noTaskImmIds.Contains(r.ImmId))
                .GroupBy(r => r.ImmId)
                .Select(g => new { ImmId = g.Key, StartTime = g.Max(r => r.StartTime) })
                .ToListAsync();

            if (openRuns.Count > 0)
            {
                var runImmIds = openRuns.Select(r => r.ImmId).ToList();
                var minStart = openRuns.Min(r => r.StartTime);
                var orphanCycles = await _context.ImmCycles
                    .Where(c => c.TaskId == null && runImmIds.Contains(c.ImmId) && c.EndTime != null && c.EndTime >= minStart)
                    .Select(c => new { c.ImmId, c.EndTime })
                    .ToListAsync();

                foreach (var run in openRuns)
                {
                    var count = orphanCycles.Count(c => c.ImmId == run.ImmId && c.EndTime >= run.StartTime);
                    if (count > 0)
                        imms.First(d => d.Id == run.ImmId).CycleCount = count;
                }
            }
        }

        var activeTaskStatuses = await query
            .Select(i => new
            {
                ImmId = i.Id,
                TaskStatus = (Core.Enums.TaskStatus?)i.ShiftTasks
                    .Where(t => t.Status == Core.Enums.TaskStatus.InProgress || t.Status == Core.Enums.TaskStatus.Setup)
                    .Select(t => (Core.Enums.TaskStatus?)t.Status)
                    .FirstOrDefault()
            })
            .ToDictionaryAsync(x => x.ImmId, x => x.TaskStatus);

        var openDowntimeImmIds = (await _context.Events
            .Where(e => e.EventType == Core.Enums.EventType.Downtime && e.EndTime == null)
            .Select(e => e.ImmId)
            .Distinct()
            .ToListAsync())
            .ToHashSet();

        foreach (var dto in imms)
        {
            var statusEntry = _statusCache.GetEntry(dto.Id);
            var cacheEntry = _immCache.GetEntry(dto.Id);
            dto.Status = statusEntry?.Status ?? ImmStatus.Offline;
            dto.LastUpdate = MaxDateTime(statusEntry?.SinceUtc, cacheEntry?.LastMessageAt);
            dto.LastCycleTime = ToCycleSeconds(cacheEntry?.LastCycleDurationSeconds);

            var rawForEff = statusEntry?.Status ?? ImmStatus.Offline;
            var taskForEff = Core.Enums.ActiveTaskStatusMap.From(
                activeTaskStatuses.TryGetValue(dto.Id, out var ts) ? ts : null);
            var hasOpenDt = openDowntimeImmIds.Contains(dto.Id);
            var thresholdPassed = statusEntry != null &&
                (DateTime.UtcNow - statusEntry.SinceUtc).TotalSeconds >= _downtime.IdleThresholdSeconds;
            dto.EffectiveStatus = ImmEffectiveStatus.Resolve(rawForEff, taskForEff, hasOpenDt, thresholdPassed);
        }

        return Ok(imms);
    }

    /// <summary>
    /// Получить данные ТПА по ID
    /// </summary>
    [HttpGet("{id:guid}")]
    [Authorize(Roles = $"{Roles.Admin},{Roles.Manager},{Roles.Adjuster},{Roles.Observer},{Roles.Emulator},{Roles.Operator}")]
    public async Task<ActionResult<ImmDto>> GetImmById(Guid id)
    {
        var imm = await _context.Imms
            .Include(i => i.Template)
            .FirstOrDefaultAsync(i => i.Id == id);

        if (imm == null)
            return NotFound();

        var dto = new ImmDto
        {
            Id = imm.Id,
            Name = imm.Name,
            InventoryNumber = imm.InventoryNumber,
            ConnectorAlias = imm.ConnectorAlias,
            TemplateId = imm.TemplateId,
            Manufacturer = imm.Template.Manufacturer,
            Model = imm.Template.Model,
            IsActive = imm.IsActive,
            CreatedAt = imm.CreatedAt,
            CommissioningDate = imm.CommissioningDate,
            Status = _statusCache.GetStatus(imm.Id)
        };

        return Ok(dto);
    }

    /// <summary>
    /// Создать новый ТПА (IMM)
    /// </summary>
    [HttpPost]
    [Authorize(Roles = $"{Roles.Admin},{Roles.Manager}")]
    public async Task<ActionResult<ImmDto>> CreateImm([FromBody] CreateImmRequestDto request)
    {
        var template = await _context.Templates.FindAsync(request.TemplateId);
        if (template == null)
            return BadRequest("Шаблон оборудования не найден");

        if (request.Id == Guid.Empty)
            return BadRequest(new { message = "ID ТПА не может быть пустым GUID" });
        if (request.Id is { } explicitId &&
            await _context.Imms.IgnoreQueryFilters().AnyAsync(i => i.Id == explicitId))
            return Conflict(new { code = "immIdConflict", message = "ТПА с таким ID уже существует (в том числе в архиве)" });

        var imm = new Imm
        {
            Id = request.Id ?? Guid.NewGuid(),
            Name = request.Name,
            InventoryNumber = request.InventoryNumber,
            ConnectorAlias = request.ConnectorAlias,
            CommissioningDate = request.CommissioningDate.HasValue
                ? DateTime.SpecifyKind(request.CommissioningDate.Value.Date, DateTimeKind.Utc)
                : null,
            TemplateId = request.TemplateId,
            IsActive = true
        };

        _context.Imms.Add(imm);
        try
        {
            await _context.SaveChangesAsync();
        }
        catch (DbUpdateException ex) when (ex.InnerException is Npgsql.PostgresException
                                           { SqlState: "23505", ConstraintName: "PK_Imms" })
        {
            return Conflict(new { code = "immIdConflict", message = "ТПА с таким ID уже существует (в том числе в архиве)" });
        }
        catch (DbUpdateException ex) when (ex.InnerException is Npgsql.PostgresException
                                           { SqlState: "23505", ConstraintName: "IX_Imms_InventoryNumber" })
        {
            return Conflict(new { code = "inventoryNumberConflict", message = "Инвентарный номер уже занят" });
        }

        var dto = new ImmDto
        {
            Id = imm.Id,
            Name = imm.Name,
            InventoryNumber = imm.InventoryNumber,
            ConnectorAlias = imm.ConnectorAlias,
            TemplateId = imm.TemplateId,
            Manufacturer = template.Manufacturer,
            Model = template.Model,
            IsActive = imm.IsActive,
            CreatedAt = imm.CreatedAt,
            CommissioningDate = imm.CommissioningDate,
            Status = _statusCache.GetStatus(imm.Id)
        };

        return CreatedAtAction(nameof(GetImmById), new { id = imm.Id }, dto);
    }

    /// <summary>
    /// Обновить данные ТПА
    /// </summary>
    [HttpPut("{id:guid}")]
    [Authorize(Roles = $"{Roles.Admin},{Roles.Manager}")]
    public async Task<IActionResult> UpdateImm(Guid id, [FromBody] UpdateImmRequestDto request)
    {
        var imm = await _context.Imms.FindAsync(id);
        if (imm == null)
            return NotFound();

        if (request.Name != null)
            imm.Name = request.Name;
        if (request.InventoryNumber != null)
            imm.InventoryNumber = request.InventoryNumber;
        if (request.ConnectorAlias != null)
            imm.ConnectorAlias = request.ConnectorAlias;
        if (request.CommissioningDate.HasValue)
            imm.CommissioningDate = DateTime.SpecifyKind(request.CommissioningDate.Value.Date, DateTimeKind.Utc);
        var archiving = request.IsActive == false && imm.IsActive;
        // Блокировка — до сохранения: иначе между закрытием простоя и архивом мог бы открыться новый.
        using var downtimeGate = archiving ? await DowntimeGate.AcquireAsync(id, HttpContext.RequestAborted) : null;
        // PZP-07b: в архив — только ТПА без незавершённых заданий.
        if (archiving)
        {
            var open = await _context.ShiftTasks
                .Where(t => t.ImmId == id && OpenTaskStatuses.All.Contains(t.Status))
                .OrderBy(t => t.PlannedDate)
                .Select(t => new { t.PlannedDate, MoldName = t.Mold.Name })
                .Take(5)
                .ToListAsync();
            if (open.Count > 0)
                return BadRequest("Нельзя перевести ТПА в архив: есть незавершённые задания — "
                    + string.Join(", ", open.Select(o => $"ПФ «{o.MoldName}» на {o.PlannedDate:dd.MM.yyyy}")) + ".");

            // BL-77: ручной простой сам не закрывается и в отчётах набирал бы время бесконечно.
            var now = DateTime.UtcNow;
            var downtimes = await _context.Events
                .Where(e => e.ImmId == id && e.EventType == Core.Enums.EventType.Downtime && e.EndTime == null)
                .ToListAsync();
            foreach (var downtime in downtimes)
                downtime.EndTime = downtime.StartTime > now ? downtime.StartTime : now;
        }

        if (request.IsActive.HasValue)
            imm.IsActive = request.IsActive.Value;

        await _context.SaveChangesAsync();

        return NoContent();
    }

    /// <summary>
    /// Текущий статус ТПА (для дашборда)
    /// </summary>
    [HttpGet("{id:guid}/status")]
    [Authorize(Roles = $"{Roles.Admin},{Roles.Manager},{Roles.Adjuster},{Roles.Observer},{Roles.Emulator},{Roles.Operator}")]
    public async Task<ActionResult<ImmStatusDto>> GetImmStatus(Guid id)
    {
        var imm = await _context.Imms.FindAsync(id);
        if (imm == null)
            return NotFound();

        var currentTask = await _context.ShiftTasks
            .FirstOrDefaultAsync(t => t.ImmId == id &&
                (t.Status == Core.Enums.TaskStatus.InProgress || t.Status == Core.Enums.TaskStatus.Setup));

        var entry = _statusCache.GetEntry(id);

        var cacheEntry = _immCache.GetEntry(id);

        var hasOpenDt = await _context.Events.AnyAsync(e =>
            e.ImmId == id && e.EventType == Core.Enums.EventType.Downtime && e.EndTime == null);
        var taskForEff = Core.Enums.ActiveTaskStatusMap.From(currentTask?.Status);
        var rawForEff = entry?.Status ?? ImmStatus.Offline;
        var thresholdPassed = entry != null &&
            (DateTime.UtcNow - entry.SinceUtc).TotalSeconds >= _downtime.IdleThresholdSeconds;
        var effective = ImmEffectiveStatus.Resolve(rawForEff, taskForEff, hasOpenDt, thresholdPassed);

        return Ok(new ImmStatusDto
        {
            ImmId = imm.Id,
            Status = entry?.Status ?? ImmStatus.Offline,
            EffectiveStatus = effective,
            CurrentTaskId = currentTask?.Id,
            CurrentMoldId = currentTask?.MoldId,
            CurrentCycleTime = ToCycleSeconds(cacheEntry?.LastCycleDurationSeconds),
            LastUpdate = MaxDateTime(entry?.SinceUtc, cacheEntry?.LastMessageAt) ?? DateTime.MinValue
        });
    }

    /// <summary>
    /// Метаданные сигналов ТПА (для чекбоксов выбора) — из шаблона оборудования.
    /// </summary>
    [HttpGet("{id:guid}/signals")]
    [Authorize(Roles = $"{Roles.Admin},{Roles.Manager},{Roles.Observer}")]
    public async Task<ActionResult<IEnumerable<TelemetrySignalMetaDto>>> GetImmSignals(Guid id)
    {
        var imm = await _context.Imms.FirstOrDefaultAsync(i => i.Id == id);
        if (imm == null) return NotFound();

        var template = _templateCache.GetById(imm.TemplateId);
        var signals = (template?.Sensors ?? new List<SensorTemplate>())
            .Select(s => new TelemetrySignalMetaDto
            {
                ParameterName = s.ParameterName,
                Name = s.Name,
                Type = s.ParameterType,
            })
            .ToList();

        return Ok(signals);
    }

    /// <summary>
    /// Агрегированное окно телеметрии одного ТПА: сигналы + циклы + сегменты эффективного статуса.
    /// </summary>
    [HttpGet("{id:guid}/telemetry-dashboard")]
    [Authorize(Roles = $"{Roles.Admin},{Roles.Manager},{Roles.Observer}")]
    public async Task<ActionResult<TelemetryDashboardDto>> GetTelemetryDashboard(
        Guid id,
        [FromQuery] DateTime from,
        [FromQuery] DateTime to,
        [FromQuery] List<string>? parameters = null,
        [FromQuery] DateTime? pointsFrom = null)
    {
        // Guard: хотя бы один сигнал.
        if (parameters == null || parameters.Count == 0)
            return BadRequest("Выберите хотя бы один сигнал.");

        var fromUtc = DateTime.SpecifyKind(from, DateTimeKind.Utc);
        var toUtc   = DateTime.SpecifyKind(to,   DateTimeKind.Utc);

        // Guard: корректность и ширина окна.
        if (toUtc <= fromUtc)
            return BadRequest("Конец периода должен быть позже начала.");
        if (toUtc - fromUtc > TimeSpan.FromHours(_telemetryDashboard.MaxWindowHours))
            return BadRequest($"Период не может превышать {_telemetryDashboard.MaxWindowHours} ч.");

        var imm = await _context.Imms.FirstOrDefaultAsync(i => i.Id == id);
        if (imm == null) return NotFound();

        var nowUtc = DateTime.UtcNow;
        var effectiveTo = toUtc < nowUtc ? toUtc : nowUtc;

        // Дельта-подгрузка live: точки телеметрии берём от pointsFrom (если задан и внутри окна),
        // а циклы/статус-сегменты — всегда за полное окно [fromUtc, effectiveTo].
        var pointsFromUtc = pointsFrom.HasValue
            ? DateTime.SpecifyKind(pointsFrom.Value, DateTimeKind.Utc)
            : fromUtc;
        if (pointsFromUtc < fromUtc) pointsFromUtc = fromUtc;

        // Типы сигналов из шаблона (для оси/дорожки на фронте).
        var template = _templateCache.GetById(imm.TemplateId);
        var typeByName = (template?.Sensors ?? new List<SensorTemplate>())
            .GroupBy(s => s.ParameterName)
            .ToDictionary(g => g.Key, g => g.First().ParameterType);

        // PZP-39: разрешаем имена в StreamId; отсутствующий поток означает пустой сигнал
        // без обращения к большой таблице. Рабочий список дедуплицирован, исходный
        // список parameters сохраняется для прежнего формирования ответа.
        var requestedNames = parameters.Distinct(StringComparer.Ordinal).ToArray();
        var streamIdsByName = await _streamResolver.ResolveForReadAsync(
            id, requestedNames, HttpContext.RequestAborted);
        var streamIds = streamIdsByName.Values.Distinct().ToArray();
        var nameByStreamId = new Dictionary<int, string>();
        foreach (var (name, streamId) in streamIdsByName)
            nameByStreamId.TryAdd(streamId, name);

        // Телеметрия окна с guard по объёму (Take N+1): per-stream range seeks с внутренним
        // лимитом, затем глобальный ORDER BY + LIMIT. Внутренний лимит не меняет семантику:
        // строка дальше первых MaxPoints+1 записей своего потока не может войти в первые
        // MaxPoints+1 записей объединённого окна.
        var maxPoints = _telemetryDashboard.MaxPoints;
        var maxPointsPlusOne = maxPoints + 1;
        var rows = streamIds.Length == 0
            ? new List<TelemetryPointRow>()
            : await _context.Database.SqlQuery<TelemetryPointRow>($"""
                SELECT per_stream."StreamId", per_stream."Timestamp", per_stream."ValueNumeric", per_stream."ValueText"
                FROM unnest({streamIds}) AS requested("StreamId")
                CROSS JOIN LATERAL (
                    SELECT t."StreamId", t."Timestamp", t."ValueNumeric", t."ValueText"
                    FROM "Telemetry" t
                    WHERE t."StreamId" = requested."StreamId"
                      AND t."Timestamp" >= {pointsFromUtc}
                      AND t."Timestamp" <= {effectiveTo}
                    ORDER BY t."Timestamp"
                    LIMIT {maxPointsPlusOne}
                ) per_stream
                ORDER BY per_stream."Timestamp"
                LIMIT {maxPointsPlusOne}
                """).ToListAsync();

        var truncated = rows.Count > maxPoints;
        if (truncated) rows = rows.Take(maxPoints).ToList();

        var pointsByName = rows
            .GroupBy(r => nameByStreamId[r.StreamId])
            .ToDictionary(g => g.Key, g => g.Select(r => new TelemetryPointDto
            {
                T = r.Timestamp, Num = r.ValueNumeric, Txt = r.ValueText
            }).ToList());

        // Канонический список на имя: дубликаты параметра разделяют один объект,
        // поэтому carry-in ниже добавляется один раз и попадает во все дубликаты.
        foreach (var name in requestedNames)
            pointsByName.TryAdd(name, new List<TelemetryPointDto>());

        var signals = parameters.Select(p => new TelemetrySignalDto
        {
            ParameterName = p,
            Type = typeByName.TryGetValue(p, out var tp) ? tp : "string",
            Points = pointsByName[p],
        }).ToList();

        // Seed-точка (carry-in): значение сигнала на левой границе окна берём из последней записи
        // ДО начала окна. Только на полном запросе (pointsFrom не задан) — на дельта-тике клиент
        // сам держит carry-in из своего кеша. Один пакетный запрос на все потоки.
        if (pointsFrom == null && streamIds.Length > 0)
        {
            var seeds = await _context.Database.SqlQuery<TelemetryPointRow>($"""
                SELECT per_stream."StreamId", per_stream."Timestamp", per_stream."ValueNumeric", per_stream."ValueText"
                FROM unnest({streamIds}) AS requested("StreamId")
                CROSS JOIN LATERAL (
                    SELECT t."StreamId", t."Timestamp", t."ValueNumeric", t."ValueText"
                    FROM "Telemetry" t
                    WHERE t."StreamId" = requested."StreamId"
                      AND t."Timestamp" < {fromUtc}
                    ORDER BY t."Timestamp" DESC
                    LIMIT 1
                ) per_stream
                """).ToListAsync();
            var seedByStreamId = seeds.ToDictionary(s => s.StreamId);
            foreach (var (name, streamId) in streamIdsByName)
            {
                if (!seedByStreamId.TryGetValue(streamId, out var seed))
                    continue;
                if (pointsByName.TryGetValue(name, out var points))
                {
                    points.Insert(0, new TelemetryPointDto { T = seed.Timestamp, Num = seed.ValueNumeric, Txt = seed.ValueText });
                }
            }
        }

        var cycles = await _context.ImmCycles
            .Where(c => c.ImmId == id && c.StartTime < effectiveTo && (c.EndTime == null || c.EndTime > fromUtc))
            .OrderBy(c => c.StartTime)
            .Select(c => new TelemetryCycleDto { Start = c.StartTime, End = c.EndTime, IsSuccessful = c.IsSuccessful, Cushion = c.Cushion })
            .ToListAsync();

        var inputs = (await _effectiveStatusHistory.GatherAsync(new[] { id }, fromUtc, toUtc, effectiveTo, HttpContext.RequestAborted))[id];
        var statusSegments = EffectiveStatusTimeline.Build(inputs.Raw, inputs.Tasks, inputs.Downtimes, fromUtc, effectiveTo)
            .Select(s => new EffectiveStatusSegmentDto
            {
                EffectiveStatus = s.EffectiveStatus, ChangedAt = s.Start, EndedAt = s.End
            })
            .ToList();

        return Ok(new TelemetryDashboardDto
        {
            Signals = signals,
            Cycles = cycles,
            StatusSegments = statusSegments,
            Truncated = truncated,
        });
    }

    /// <summary>
    /// История статусов ТПА за период (для таймлайна смены)
    /// </summary>
    [HttpGet("{id:guid}/status-history")]
    [Authorize(Roles = $"{Roles.Admin},{Roles.Manager},{Roles.Adjuster},{Roles.Observer}")]
    public async Task<ActionResult<IEnumerable<ImmStatusSegmentDto>>> GetImmStatusHistory(
        Guid id,
        [FromQuery] DateTime from,
        [FromQuery] DateTime to)
    {
        var immExists = await _context.Imms.AnyAsync(i => i.Id == id);
        if (!immExists)
            return NotFound();

        var segments = await _context.ImmStatusHistory
            .Where(h => h.ImmId == id && h.ChangedAt < to && (h.EndedAt == null || h.EndedAt > from))
            .OrderBy(h => h.ChangedAt)
            .Select(h => new ImmStatusSegmentDto
            {
                Status = h.Status,
                ChangedAt = h.ChangedAt,
                EndedAt = h.EndedAt
            })
            .ToListAsync();

        return Ok(segments);
    }

    /// <summary>
    /// История эффективного состояния ТПА за период (реконструкция наложением рядов).
    /// </summary>
    [HttpGet("{id:guid}/effective-status-history")]
    [Authorize(Roles = $"{Roles.Admin},{Roles.Manager},{Roles.Adjuster},{Roles.Observer}")]
    public async Task<ActionResult<IEnumerable<EffectiveStatusSegmentDto>>> GetImmEffectiveStatusHistory(
        Guid id,
        [FromQuery] DateTime from,
        [FromQuery] DateTime to)
    {
        var immExists = await _context.Imms.AnyAsync(i => i.Id == id);
        if (!immExists)
            return NotFound();

        var fromUtc = DateTime.SpecifyKind(from, DateTimeKind.Utc);
        var toUtc   = DateTime.SpecifyKind(to,   DateTimeKind.Utc);
        var nowUtc = DateTime.UtcNow;
        var effectiveTo = toUtc < nowUtc ? toUtc : nowUtc;

        var inputs = (await _effectiveStatusHistory.GatherAsync(new[] { id }, fromUtc, toUtc, effectiveTo, HttpContext.RequestAborted))[id];

        var segments = EffectiveStatusTimeline.Build(inputs.Raw, inputs.Tasks, inputs.Downtimes, fromUtc, effectiveTo);

        var dto = segments.Select(s => new EffectiveStatusSegmentDto
        {
            EffectiveStatus = s.EffectiveStatus,
            ChangedAt = s.Start,
            EndedAt = s.End,
        });

        return Ok(dto);
    }

    /// <summary>
    /// Получить статистику по циклам за период
    /// </summary>
    [HttpGet("{id:guid}/statistics")]
    [Authorize(Roles = $"{Roles.Admin},{Roles.Manager}")]
    public Task<ActionResult<ImmStatisticsDto>> GetImmStatistics(
        Guid id,
        [FromQuery] DateTime from,
        [FromQuery] DateTime to,
        [FromQuery] Guid? taskId = null)
    {
        // TODO: Реализовать агрегацию данных из событий и телеметрии
        var statistics = new ImmStatisticsDto
        {
            ImmId = id,
            PeriodFrom = from,
            PeriodTo = to,
            TotalCycles = 0,
            CyclesByTask = new List<TaskCycleStatsDto>(),
            CyclesInSetup = 0,
            CyclesInAlarm = 0,
            AvgCycleTime = 0
        };

        return Task.FromResult<ActionResult<ImmStatisticsDto>>(Ok(statistics));
    }

    /// <summary>
    /// Получить QR-код для ТПА
    /// </summary>
    [HttpGet("{id:guid}/qr")]
    [Authorize(Roles = $"{Roles.Admin},{Roles.Manager}")]
    public async Task<ActionResult<QrCodeDto>> GetImmQr(Guid id)
    {
        var imm = await _context.Imms.FindAsync(id);
        if (imm == null)
            return NotFound();

        var qrData = JsonSerializer.Serialize(new
        {
            entity = "machine",
            id = imm.Id
        });

        var dto = new QrCodeDto
        {
            EntityType = "machine",
            EntityId = imm.Id.ToString(),
            QrData = qrData
        };

        return Ok(dto);
    }

    private static DateTime? MaxDateTime(DateTime? a, DateTime? b)
    {
        if (a == null) return b;
        if (b == null) return a;
        return a > b ? a : b;
    }

    private static decimal? ToCycleSeconds(double? seconds)
        => seconds is { } s ? Math.Round((decimal)s, 1) : null;
}