using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Control.Core.DTOs.Notifications;
using Control.Core.Enums;
using Control.Core.Interfaces;
using Control.Core.Notifications;

namespace Control.API.Controllers;

/// <summary>MUN-09: личные уведомления текущего пользователя и подписки руководителей.</summary>
[ApiController]
[Route("api/notifications")]
[Authorize(Policy = "NotificationRecipients")]
public class NotificationsController : ControllerBase
{
    private const int DefaultLimit = 30;
    private const int MaxLimit = 100;

    private readonly INotificationService _service;

    public NotificationsController(INotificationService service) => _service = service;

    private string UserId => User.FindFirstValue(ClaimTypes.NameIdentifier) ?? string.Empty;

    [HttpGet]
    public async Task<ActionResult<NotificationPageDto>> GetList(
        [FromQuery] NotificationType? type = null,
        [FromQuery] NotificationStatus? status = null,
        [FromQuery] DateTime? from = null,
        [FromQuery] DateTime? to = null,
        [FromQuery] long? cursor = null,
        [FromQuery] int limit = DefaultLimit,
        CancellationToken ct = default)
    {
        if (from.HasValue) from = DateTime.SpecifyKind(from.Value, DateTimeKind.Utc);
        if (to.HasValue)   to   = DateTime.SpecifyKind(to.Value,   DateTimeKind.Utc);

        return await _service.ListAsync(UserId, type, status, from, to, cursor, Math.Clamp(limit, 1, MaxLimit), ct);
    }

    [HttpGet("poll")]
    public async Task<ActionResult<NotificationPollDto>> Poll([FromQuery] long? afterId = null,
        CancellationToken ct = default) =>
        await _service.PollAsync(UserId, afterId, ct);

    [HttpPost("{id:long}/read")]
    public async Task<IActionResult> MarkRead(long id, CancellationToken ct) =>
        await _service.MarkReadAsync(UserId, id, ct) ? NoContent() : NotFound();

    [HttpGet("subscriptions")]
    [Authorize(Policy = "ManagerOrAdmin")]
    public async Task<ActionResult<IReadOnlyList<NotificationSubscriptionDto>>> GetSubscriptions(CancellationToken ct)
    {
        // Маппинг входящих клеймов выключен: роль лежит в "role", а не в ClaimTypes.Role.
        var role = Enum.Parse<UserRole>(User.FindFirstValue("role")!);
        return Ok(await _service.GetSubscriptionsAsync(UserId, role, ct));
    }

    [HttpPut("subscriptions/{type}")]
    [Authorize(Policy = "ManagerOrAdmin")]
    public async Task<IActionResult> SetSubscription(NotificationType type,
        [FromBody] NotificationSubscriptionUpdateDto dto, CancellationToken ct)
    {
        // Привязка пропускает числа: проверяем, что вид подписной.
        if (!SubscriptionDefaults.Types.Contains(type))
            return Problem(statusCode: StatusCodes.Status400BadRequest, title: "На этот вид подписки нет");

        await _service.SetSubscriptionAsync(UserId, type, dto.IsEnabled, ct);
        return NoContent();
    }
}
