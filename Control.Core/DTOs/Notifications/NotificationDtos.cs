using System.Text.Json.Serialization;
using Control.Core.Enums;

namespace Control.Core.DTOs.Notifications;

public enum NotificationStatus { New, Read }

public sealed record NotificationRowDto(long Id, string Text, Guid ImmId, Guid? TaskId, NotificationStatus Status);

/// <summary>
/// <paramref name="Rows"/> заполнен только у сводной строки; <paramref name="UnreadIds"/> — непрочитанные строки
/// элемента.
/// </summary>
public sealed record NotificationItemDto(long Id, NotificationType Type, string Text, Guid ImmId, Guid? TaskId,
    Guid? SourceId, DateTime OccurredAt, DateTime CreatedAt, NotificationStatus Status,
    IReadOnlyList<NotificationRowDto>? Rows, IReadOnlyList<long> UnreadIds);

public sealed record NotificationPageDto(IReadOnlyList<NotificationItemDto> Items, long? NextCursor);

public sealed record NotificationPollDto(int UnreadCount, long LastId, IReadOnlyList<NotificationItemDto> Items);

public sealed record NotificationSubscriptionDto(NotificationType Type, bool IsEnabled);

// JsonRequired: тело без isEnabled — ошибка 400, а не выключение подписки.
public sealed record NotificationSubscriptionUpdateDto([property: JsonRequired] bool IsEnabled);
