using Control.Core.DTOs.ShiftPlans;
using Control.Core.DTOs.ShiftStaffing;

namespace Control.Core.Interfaces;

public interface IShiftStaffingService
{
    Task<NearestShiftDto> GetNearestAsync(string userId, CancellationToken ct);
    Task<IReadOnlyList<ShiftStaffingSummaryDto>> GetHistoryAsync(string userId, CancellationToken ct);
    Task<ShiftStaffingItemDto> GetItemAsync(Guid itemId, StaffingCaller caller, CancellationToken ct);
    Task<ShiftStaffingTaskDto> GetTaskAsync(
        Guid itemId, Guid taskId, StaffingCaller caller, CancellationToken ct);
    Task<IReadOnlyList<StaffPersonDto>> GetOperatorsAsync(StaffingCaller caller, CancellationToken ct);
    Task<ShiftOperatorAssignmentDto> AssignAsync(
        Guid itemId, AssignOperatorRequest request, StaffingCaller caller, CancellationToken ct);
    Task<ShiftOperatorAssignmentDto> FinishAsync(
        Guid assignmentId, FinishOperatorWorkRequest request, StaffingCaller caller, CancellationToken ct);
    Task<ShiftOperatorAssignmentDto> UpdateIntervalAsync(
        Guid assignmentId, UpdateOperatorIntervalRequest request, StaffingCaller caller, CancellationToken ct);
    Task DeleteAssignmentAsync(Guid assignmentId, StaffingCaller caller, CancellationToken ct);
}
