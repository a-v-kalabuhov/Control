using Microsoft.EntityFrameworkCore;
using Control.Core.DTOs.MobileDevices;
using Control.Core.Entities;
using Control.Core.Enums;
using Control.Core.Interfaces;
using Control.Core.MobileDevices;
using Control.Infrastructure.Data;

namespace Control.Infrastructure.Services;

public sealed class MobileDeviceService : IMobileDeviceService
{
    private readonly ControlDbContext _context;
    private readonly TimeProvider _timeProvider;

    public MobileDeviceService(ControlDbContext context, TimeProvider timeProvider)
    {
        _context = context;
        _timeProvider = timeProvider;
    }

    public async Task<IReadOnlyList<MobileDeviceDto>> ListAsync(CancellationToken ct) =>
        await _context.MobileDevices.AsNoTracking()
            .OrderByDescending(d => d.LastSeenAt)
            .Select(d => new MobileDeviceDto
            {
                Id = d.Id,
                Name = d.Name,
                Model = d.Model,
                OsVersion = d.OsVersion,
                AppVersion = d.AppVersion,
                Note = d.Note,
                Status = d.Status,
                RequestedBy = d.RequestedBy.FullName,
                CreatedAt = d.CreatedAt,
                StatusChangedBy = d.StatusChangedBy != null ? d.StatusChangedBy.FullName : null,
                StatusChangedAt = d.StatusChangedAt,
                LastUser = d.LastUser.FullName,
                SignedInAt = d.SignedInAt,
                IsSignedIn = d.SessionId != null,
                LastSeenAt = d.LastSeenAt
            })
            .ToListAsync(ct);

    public Task<int> CountPendingAsync(CancellationToken ct) =>
        _context.MobileDevices.CountAsync(d => d.Status == MobileDeviceStatus.Pending, ct);

    public async Task<bool> ApproveAsync(Guid id, string actorId, CancellationToken ct)
    {
        var now = _timeProvider.GetUtcNow().UtcDateTime;
        var rows = await _context.MobileDevices
            .Where(d => d.Id == id && d.Status != MobileDeviceStatus.Approved)
            .ExecuteUpdateAsync(s => s
                .SetProperty(d => d.Status, MobileDeviceStatus.Approved)
                .SetProperty(d => d.StatusChangedById, actorId)
                .SetProperty(d => d.StatusChangedAt, now), ct);
        // Ноль строк — повтор (не ошибка, автор и время прежние) или устройства нет.
        return rows > 0 || await ExistsAsync(id, ct);
    }

    public async Task<bool> BlockAsync(Guid id, string actorId, CancellationToken ct)
    {
        var now = _timeProvider.GetUtcNow().UtcDateTime;
        var rows = await _context.MobileDevices
            .Where(d => d.Id == id && d.Status != MobileDeviceStatus.Blocked)
            .ExecuteUpdateAsync(s => s
                .SetProperty(d => d.Status, MobileDeviceStatus.Blocked)
                .SetProperty(d => d.SessionId, (Guid?)null)
                .SetProperty(d => d.StatusChangedById, actorId)
                .SetProperty(d => d.StatusChangedAt, now), ct);
        return rows > 0 || await ExistsAsync(id, ct);
    }

    public async Task<bool> SetNoteAsync(Guid id, string? note, CancellationToken ct)
    {
        var text = MobileDeviceText.Normalize(note, MobileDevice.NoteMaxLength);
        var rows = await _context.MobileDevices
            .Where(d => d.Id == id)
            .ExecuteUpdateAsync(s => s.SetProperty(d => d.Note, text), ct);
        return rows > 0;
    }

    public async Task<bool> DeleteAsync(Guid id, CancellationToken ct) =>
        await _context.MobileDevices.Where(d => d.Id == id).ExecuteDeleteAsync(ct) > 0;

    private Task<bool> ExistsAsync(Guid id, CancellationToken ct) =>
        _context.MobileDevices.AnyAsync(d => d.Id == id, ct);
}
