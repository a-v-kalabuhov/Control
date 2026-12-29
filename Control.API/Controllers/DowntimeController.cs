using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Control.Core.DTOs.Downtime;
using Control.Core.Entities;
using Control.Infrastructure.Data;
using Control.Infrastructure.Services;
using Control.Shared.Constants;

namespace Control.API.Controllers;

[ApiController]
[Route("api/[controller]")]
[Authorize]
public class DowntimeController : ControllerBase
{
    private readonly ControlDbContext _context;

    public DowntimeController(ControlDbContext context)
    {
        _context = context;
    }

    /// <summary>
    /// Справочник причин простоев
    /// </summary>
    [HttpGet("reasons")]
    [Authorize(Roles = $"{Roles.Admin},{Roles.Manager},{Roles.Adjuster}")]
    public async Task<ActionResult<IEnumerable<DowntimeReasonDto>>> GetDowntimeReasons(
        [FromQuery] bool? isActive = null,
        [FromQuery] string? type = null)
    {
        var query = _context.DowntimeReasons.AsQueryable();

        if (isActive.HasValue)
            query = query.Where(r => r.IsActive == isActive.Value);
        if (!string.IsNullOrEmpty(type))
            query = query.Where(r => r.Type == type);

        var reasons = await query.ToListAsync();

        var dtos = reasons.Select(r => new DowntimeReasonDto
        {
            Id = r.Id,
            Name = r.Name,
            Type = r.Type,
            IsActive = r.IsActive
        }).ToList();

        return Ok(dtos);
    }

    /// <summary>
    /// Добавить причину простоя
    /// </summary>
    [HttpPost("reasons")]
    [Authorize(Roles = $"{Roles.Admin},{Roles.Manager}")]
    public async Task<ActionResult<DowntimeReasonDto>> CreateDowntimeReason([FromBody] CreateDowntimeReasonRequestDto request)
    {
        var reason = new DowntimeReason
        {
            Name = request.Name,
            Type = request.Type,
            IsActive = true
        };

        _context.DowntimeReasons.Add(reason);
        await _context.SaveChangesAsync();

        var dto = new DowntimeReasonDto
        {
            Id = reason.Id,
            Name = reason.Name,
            Type = reason.Type,
            IsActive = reason.IsActive
        };

        return CreatedAtAction(nameof(GetDowntimeReasons), new { }, dto);
    }

    /// <summary>
    /// Редактировать причину простоя. Наименование обязательно и не должно дублировать
    /// уже имеющуюся в справочнике причину.
    /// </summary>
    [HttpPut("reasons/{id}")]
    [Authorize(Roles = $"{Roles.Admin},{Roles.Manager}")]
    public async Task<ActionResult<DowntimeReasonDto>> UpdateDowntimeReason(Guid id, [FromBody] UpdateDowntimeReasonRequestDto request)
    {
        var reason = await _context.DowntimeReasons.FindAsync(id);
        if (reason == null)
            return NotFound("Причина простоя не найдена");

        var name = (request.Name ?? string.Empty).Trim();
        if (string.IsNullOrEmpty(name))
            return BadRequest("Наименование причины обязательно");

        var duplicate = await _context.DowntimeReasons
            .AnyAsync(r => r.Id != id && r.Name.ToLower() == name.ToLower());
        if (duplicate)
            return Conflict("Причина с таким наименованием уже существует");

        reason.Name = name;
        reason.Type = request.Type;
        reason.IsActive = request.IsActive;
        await _context.SaveChangesAsync();

        return Ok(new DowntimeReasonDto
        {
            Id = reason.Id,
            Name = reason.Name,
            Type = reason.Type,
            IsActive = reason.IsActive
        });
    }

    /// <summary>
    /// Удалить причину простоя. Разрешено только если причина не использовалась
    /// ни в одной записи журнала простоев.
    /// </summary>
    [HttpDelete("reasons/{id}")]
    [Authorize(Roles = $"{Roles.Admin},{Roles.Manager}")]
    public async Task<IActionResult> DeleteDowntimeReason(Guid id)
    {
        var reason = await _context.DowntimeReasons.FindAsync(id);
        if (reason == null)
            return NotFound("Причина простоя не найдена");

        var isUsed = await _context.Events.AnyAsync(e => e.ReasonId == id);
        if (isUsed)
            return Conflict("Причина использовалась в журнале простоев и не может быть удалена. Сделайте её неактивной.");

        _context.DowntimeReasons.Remove(reason);
        await _context.SaveChangesAsync();

        return NoContent();
    }

    /// <summary>
    /// Начать простой (вручную). Если на ТПА уже открыт авто-простой, причина записывается в него:
    /// открытый простой у ТПА один. При открытом ручном — 409.
    /// </summary>
    [HttpPost("events/downtime/start")]
    [Authorize(Roles = $"{Roles.Adjuster},{Roles.Manager}")]
    public async Task<IActionResult> StartDowntime([FromBody] StartDowntimeRequestDto request)
    {
        var imm = await _context.Imms.FindAsync(request.ImmId);
        if (imm == null)
            return NotFound("ТПА не найден");

        var reason = await _context.DowntimeReasons.FindAsync(request.ReasonId);
        if (reason == null)
            return NotFound("Причина простоя не найдена");

        using var gate = await DowntimeGate.AcquireAsync(request.ImmId, HttpContext.RequestAborted);

        // Перечитываем под блокировкой: пока её ждали, ТПА могли перевести в архив (BL-77).
        await _context.Entry(imm).ReloadAsync();
        if (!imm.IsActive)
            return Conflict(new { code = "immArchived", message = "ТПА в архиве, простой на нём не регистрируется." });

        var open = await _context.Events
            .Where(e => e.ImmId == request.ImmId && e.EventType == Core.Enums.EventType.Downtime && e.EndTime == null)
            .OrderByDescending(e => e.StartTime)
            .FirstOrDefaultAsync();
        if (open is { IsAuto: false })
            return Conflict(new
            {
                code = "downtimeAlreadyOpen",
                message = "На этом ТПА уже идёт простой. Завершите его или измените причину на вкладке «Простои»."
            });
        if (open != null)
        {
            open.ReasonId = reason.Id;
            open.ReasonName = reason.Name;
            await _context.SaveChangesAsync();
            return Ok(new { eventId = open.Id, isAuto = true, message = "Причина записана в открытый простой" });
        }

        var evt = new Event
        {
            ImmId = request.ImmId,
            EventType = Core.Enums.EventType.Downtime,
            ReasonId = request.ReasonId,
            ReasonName = reason.Name,
            StartTime = request.StartTime ?? DateTime.UtcNow,
            PersonnelId = request.PersonnelId,
            IsAuto = false
        };

        _context.Events.Add(evt);
        await _context.SaveChangesAsync();

        return Ok(new { eventId = evt.Id, isAuto = false, message = "Простой начат" });
    }

    /// <summary>
    /// Завершить простой. Авто-простой закроется сам, когда ТПА начнёт работать, поэтому без
    /// <c>ConfirmAutoStop</c> — 409.
    /// </summary>
    [HttpPost("events/downtime/stop")]
    [Authorize(Roles = $"{Roles.Adjuster},{Roles.Manager}")]
    public async Task<IActionResult> StopDowntime([FromBody] StopDowntimeRequestDto request)
    {
        using var gate = await DowntimeGate.AcquireAsync(request.ImmId, HttpContext.RequestAborted);

        var evt = await _context.Events
            .Where(e => e.ImmId == request.ImmId && e.EndTime == null)
            .OrderByDescending(e => e.StartTime)
            .FirstOrDefaultAsync();

        if (evt == null)
            return NotFound("Активный простой не найден");

        if (evt.IsAuto && !request.ConfirmAutoStop)
            return Conflict(new
            {
                code = "autoDowntimeStop",
                message = "Простой зарегистрирован автоматически. Ручное завершение не требуется."
            });

        evt.EndTime = request.EndTime ?? DateTime.UtcNow;
        await _context.SaveChangesAsync();

        return Ok(new { message = "Простой завершён" });
    }

    /// <summary>
    /// История событий (аварии, простои, наладки)
    /// </summary>
    /// <param name="immId">Только этот ТПА.</param>
    /// <param name="eventType">Только события этого типа.</param>
    /// <param name="from">Начало периода: событие ещё не завершено или завершилось позже этого момента.</param>
    /// <param name="to">Конец периода (не включается): событие началось раньше этого момента.</param>
    /// <param name="withoutReason"><c>true</c> — только записи без причины.</param>
    [HttpGet("events")]
    [Authorize(Roles = $"{Roles.Admin},{Roles.Manager},{Roles.Adjuster},{Roles.Observer}")]
    public async Task<ActionResult<IEnumerable<EventDto>>> GetEvents(
        [FromQuery] Guid? immId = null,
        [FromQuery] string? eventType = null,
        [FromQuery] DateTime? from = null,
        [FromQuery] DateTime? to = null,
        [FromQuery] bool withoutReason = false)
    {
        if (from.HasValue) from = DateTime.SpecifyKind(from.Value, DateTimeKind.Utc);
        if (to.HasValue)   to   = DateTime.SpecifyKind(to.Value,   DateTimeKind.Utc);

        var query = _context.Events
            .Include(e => e.Imm)
            .Include(e => e.Reason)
            .AsQueryable();

        if (immId.HasValue)
            query = query.Where(e => e.ImmId == immId.Value);
        if (!string.IsNullOrEmpty(eventType))
            query = query.Where(e => e.EventType.ToString() == eventType);
        if (from.HasValue)
            query = query.Where(e => e.EndTime == null || e.EndTime > from.Value);
        if (to.HasValue)
            query = query.Where(e => e.StartTime < to.Value);
        if (withoutReason)
            query = query.Where(e => e.ReasonId == null);

        var events = await query.OrderByDescending(e => e.StartTime).ToListAsync();

        var dtos = events.Select(e => new EventDto
        {
            Id = e.Id,
            ImmId = e.ImmId,
            ImmName = e.Imm.Name,
            EventType = e.EventType.ToString(),
            ReasonId = e.ReasonId,
            ReasonName = e.ReasonName,
            ErrorCode = e.ErrorCode,
            ErrorMessage = e.ErrorMessage,
            StartTime = e.StartTime,
            EndTime = e.EndTime,
            DurationSeconds = e.DurationSeconds,
            PersonnelId = e.PersonnelId,
            TaskId = e.TaskId,
            Comment = e.Comment,
            IsAuto = e.IsAuto
        }).ToList();

        return Ok(dtos);
    }

    /// <summary>
    /// Редактировать простой: причина, время окончания, комментарий.
    /// </summary>
    [HttpPatch("events/{id}")]
    [Authorize(Roles = $"{Roles.Admin},{Roles.Manager},{Roles.Adjuster}")]
    public async Task<ActionResult<EventDto>> UpdateDowntimeEvent(Guid id, [FromBody] UpdateDowntimeEventRequestDto request)
    {
        var evt = await _context.Events
            .Include(e => e.Imm)
            .FirstOrDefaultAsync(e => e.Id == id);

        if (evt == null)
            return NotFound("Событие не найдено");

        if (request.ReasonId.HasValue)
        {
            var reason = await _context.DowntimeReasons.FindAsync(request.ReasonId.Value);
            if (reason == null)
                return NotFound("Причина простоя не найдена");
            evt.ReasonId = reason.Id;
            evt.ReasonName = reason.Name;
        }

        if (request.EndTime.HasValue)
            evt.EndTime = DateTime.SpecifyKind(request.EndTime.Value, DateTimeKind.Utc);

        if (request.Comment != null)
            evt.Comment = request.Comment;

        await _context.SaveChangesAsync();

        return Ok(new EventDto
        {
            Id = evt.Id,
            ImmId = evt.ImmId,
            ImmName = evt.Imm.Name,
            EventType = evt.EventType.ToString(),
            ReasonId = evt.ReasonId,
            ReasonName = evt.ReasonName,
            ErrorCode = evt.ErrorCode,
            ErrorMessage = evt.ErrorMessage,
            StartTime = evt.StartTime,
            EndTime = evt.EndTime,
            DurationSeconds = evt.DurationSeconds,
            PersonnelId = evt.PersonnelId,
            TaskId = evt.TaskId,
            Comment = evt.Comment,
            IsAuto = evt.IsAuto
        });
    }
}