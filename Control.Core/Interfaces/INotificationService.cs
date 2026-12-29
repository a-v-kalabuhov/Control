using Control.Core.DTOs.Notifications;
using Control.Core.Enums;
using Task = System.Threading.Tasks.Task;

namespace Control.Core.Interfaces;

/// <summary>MUN-09: уведомления и подписки одного пользователя.</summary>
public interface INotificationService
{
    /// <summary>Период <c>[from, to)</c> по времени создания; фильтры и страницы — после свёртки.</summary>
    Task<NotificationPageDto> ListAsync(string userId, NotificationType? type, NotificationStatus? status,
        DateTime? from, DateTime? to, long? cursor, int limit, CancellationToken ct = default);

    /// <summary>Счётчик и непрочитанные элементы со строками новее <paramref name="afterId"/>.</summary>
    Task<NotificationPollDto> PollAsync(string userId, long? afterId, CancellationToken ct = default);

    /// <summary>Строка сводного элемента помечает всю группу; false — у пользователя такой строки нет.</summary>
    Task<bool> MarkReadAsync(string userId, long id, CancellationToken ct = default);

    Task<IReadOnlyList<NotificationSubscriptionDto>> GetSubscriptionsAsync(string userId, UserRole role,
        CancellationToken ct = default);

    Task SetSubscriptionAsync(string userId, NotificationType type, bool isEnabled, CancellationToken ct = default);
}
