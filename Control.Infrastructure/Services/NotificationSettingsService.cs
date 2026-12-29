using Microsoft.EntityFrameworkCore;
using Control.Core.Entities;
using Control.Core.Interfaces;
using Control.Infrastructure.Data;

namespace Control.Infrastructure.Services;

public class NotificationSettingsService : INotificationSettingsService
{
    private readonly ControlDbContext _db;

    public NotificationSettingsService(ControlDbContext db) => _db = db;

    public Task<NotificationSettings> GetAsync(CancellationToken ct = default) =>
        _db.NotificationSettings.SingleAsync(s => s.Id == NotificationSettings.SingletonId, ct);

    public async Task<NotificationSettings> UpdateAsync(int retentionDays, int setupOutputThresholdMinutes,
                                                        string? userId, CancellationToken ct = default)
    {
        var settings = await GetAsync(ct);
        settings.Update(retentionDays, setupOutputThresholdMinutes, userId, DateTime.UtcNow);
        await _db.SaveChangesAsync(ct);
        return settings;
    }
}
