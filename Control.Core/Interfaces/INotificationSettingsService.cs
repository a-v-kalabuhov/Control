using Control.Core.Entities;

namespace Control.Core.Interfaces;

/// <summary>Настройки уведомлений (MUN-09, ADR-0015).</summary>
public interface INotificationSettingsService
{
    Task<NotificationSettings> GetAsync(CancellationToken ct = default);

    Task<NotificationSettings> UpdateAsync(int retentionDays, int setupOutputThresholdMinutes, string? userId,
                                           CancellationToken ct = default);
}
