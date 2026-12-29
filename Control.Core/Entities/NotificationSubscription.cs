using Control.Core.Enums;

namespace Control.Core.Entities;

/// <summary>Подписка пользователя на вид уведомлений (MUN-09). Ключ — пользователь и вид.</summary>
public class NotificationSubscription
{
    public string UserId { get; set; } = string.Empty;
    public NotificationType Type { get; set; }
    public bool IsEnabled { get; set; }
    /// <summary>Случаи, начавшиеся раньше включения, уведомлений не дают.</summary>
    public DateTime EnabledAt { get; set; }
}
