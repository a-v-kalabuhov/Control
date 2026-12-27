using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Control.Core.DTOs.ShiftPlans;
using Control.Core.DTOs.ShiftStaffing;
using Control.Core.Exceptions;
using Control.Core.Interfaces;
using Control.Shared.Constants;

namespace Control.API.Controllers;

[ApiController]
[Route("api/shift-staffing")]
[Authorize(Policy = "ShiftLeadOrManagerOrAdmin")]
public class ShiftStaffingController : ControllerBase
{
    private readonly IShiftStaffingService _service;

    public ShiftStaffingController(IShiftStaffingService service) => _service = service;

    [HttpGet("nearest")]
    [Authorize(Roles = Roles.ShiftLead)]
    public Task<NearestShiftDto> Nearest(CancellationToken ct) =>
        _service.GetNearestAsync(UserId, ct);

    [HttpGet("history")]
    [Authorize(Roles = Roles.ShiftLead)]
    public Task<IReadOnlyList<ShiftStaffingSummaryDto>> History(CancellationToken ct) =>
        _service.GetHistoryAsync(UserId, ct);

    [HttpGet("items/{itemId:guid}")]
    public Task<ShiftStaffingItemDto> Item(Guid itemId, CancellationToken ct) =>
        _service.GetItemAsync(itemId, Caller, ct);

    [HttpGet("items/{itemId:guid}/tasks/{taskId:guid}")]
    [Authorize(Policy = "ShiftLeadOrManagerOrAdmin")]
    public Task<ShiftStaffingTaskDto> GetTask(Guid itemId, Guid taskId, CancellationToken ct) =>
        _service.GetTaskAsync(itemId, taskId, Caller, ct);

    [HttpGet("operators")]
    public Task<IReadOnlyList<StaffPersonDto>> Operators(CancellationToken ct) =>
        _service.GetOperatorsAsync(Caller, ct);

    [HttpPost("items/{itemId:guid}/operators")]
    [Authorize(Policy = "ShiftLeadOrManagerOrAdmin")]
    public Task<ShiftOperatorAssignmentDto> Assign(
        Guid itemId, [FromBody] AssignOperatorRequest request, CancellationToken ct) =>
        _service.AssignAsync(itemId, request, Caller, ct);

    [HttpPost("assignments/{assignmentId:guid}/finish")]
    [Authorize(Policy = "ShiftLeadOrManagerOrAdmin")]
    public Task<ShiftOperatorAssignmentDto> Finish(
        Guid assignmentId, [FromBody] FinishOperatorWorkRequest request, CancellationToken ct) =>
        _service.FinishAsync(assignmentId, request, Caller, ct);

    [HttpPut("assignments/{assignmentId:guid}/interval")]
    [Authorize(Policy = "ShiftLeadOrManagerOrAdmin")]
    public Task<ShiftOperatorAssignmentDto> UpdateInterval(
        Guid assignmentId, [FromBody] UpdateOperatorIntervalRequest request, CancellationToken ct) =>
        _service.UpdateIntervalAsync(assignmentId, request, Caller, ct);

    [HttpDelete("assignments/{assignmentId:guid}")]
    [Authorize(Policy = "ShiftLeadOrManagerOrAdmin")]
    public async Task<IActionResult> DeleteAssignment(Guid assignmentId, CancellationToken ct)
    {
        await _service.DeleteAssignmentAsync(assignmentId, Caller, ct);
        return NoContent();
    }

    private string UserId => User.FindFirstValue(ClaimTypes.NameIdentifier)
        ?? throw new ShiftAccessException("Пользователь не идентифицирован");

    private StaffingCaller Caller => new(
        UserId,
        User.IsInRole(Roles.ShiftLead),
        User.IsInRole(Roles.Manager) || User.IsInRole(Roles.Admin));
}
