using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Control.Core.DTOs.MobileDevices;
using Control.Core.Interfaces;

namespace Control.API.Controllers;

/// <summary>Подтверждение и блокировка мобильных устройств руководителем (BL-86).</summary>
[ApiController]
[Route("api/mobile-devices")]
[Authorize(Policy = "ManagerOrAdmin")]
public class MobileDevicesController : ControllerBase
{
    private readonly IMobileDeviceService _service;

    public MobileDevicesController(IMobileDeviceService service) => _service = service;

    private string UserId => User.FindFirstValue(ClaimTypes.NameIdentifier) ?? string.Empty;

    [HttpGet]
    public async Task<ActionResult<IReadOnlyList<MobileDeviceDto>>> GetList(CancellationToken ct) =>
        Ok(await _service.ListAsync(ct));

    [HttpGet("pending-count")]
    public async Task<ActionResult<MobileDevicesPendingCountDto>> GetPendingCount(CancellationToken ct) =>
        new MobileDevicesPendingCountDto { Count = await _service.CountPendingAsync(ct) };

    [HttpPost("{id:guid}/approve")]
    public async Task<IActionResult> Approve(Guid id, CancellationToken ct) =>
        await _service.ApproveAsync(id, UserId, ct) ? NoContent() : NotFound();

    [HttpPost("{id:guid}/block")]
    public async Task<IActionResult> Block(Guid id, CancellationToken ct) =>
        await _service.BlockAsync(id, UserId, ct) ? NoContent() : NotFound();

    [HttpPut("{id:guid}/note")]
    public async Task<IActionResult> SetNote(Guid id,
        [FromBody] UpdateMobileDeviceNoteRequestDto request, CancellationToken ct) =>
        await _service.SetNoteAsync(id, request.Note, ct) ? NoContent() : NotFound();

    [HttpDelete("{id:guid}")]
    public async Task<IActionResult> Delete(Guid id, CancellationToken ct) =>
        await _service.DeleteAsync(id, ct) ? NoContent() : NotFound();
}
