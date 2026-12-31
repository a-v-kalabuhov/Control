using Control.Core.DTOs.MobileDevices;

namespace Control.Core.Interfaces;

/// <summary>Управление мобильными устройствами (BL-86). false — устройства с таким Id нет.</summary>
public interface IMobileDeviceService
{
    Task<IReadOnlyList<MobileDeviceDto>> ListAsync(CancellationToken ct);
    Task<int> CountPendingAsync(CancellationToken ct);
    Task<bool> ApproveAsync(Guid id, string actorId, CancellationToken ct);
    Task<bool> BlockAsync(Guid id, string actorId, CancellationToken ct);
    Task<bool> SetNoteAsync(Guid id, string? note, CancellationToken ct);
    Task<bool> DeleteAsync(Guid id, CancellationToken ct);
}
