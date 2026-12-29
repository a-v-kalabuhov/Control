using Control.Core.Enums;

namespace Control.Core.Notifications;

/// <summary>
/// <paramref name="HorizonUtc"/> — случаи, начавшиеся раньше, отбрасываются; <paramref name="OfflineDelay"/> —
/// выдержка потери связи; <paramref name="WatchStartedAtUtc"/> — с какого момента сервер наблюдает связь сам.
/// </summary>
public sealed record NotificationRules(DateTime HorizonUtc, TimeSpan OfflineDelay, DateTime WatchStartedAtUtc);

/// <summary>
/// Случай, о котором уведомляют: <see cref="SourceKey"/> различает повторения, <see cref="AdjusterId"/>,
/// <see cref="ToLead"/> и <see cref="ToManagers"/> задают адресатов.
/// </summary>
public sealed record NotificationCase(NotificationType Type, string SourceKey, Guid? SourceId, Guid ImmId, Guid? TaskId,
    DateTime OccurredAt, string Text, string? AdjusterId, bool ToLead, bool ToManagers);
