using Control.Core.Enums;

namespace Control.Core.Notifications;

/// <summary>MUN-09: подписка руководителя по умолчанию (спека «Подписка менеджера и админа»).</summary>
public static class SubscriptionDefaults
{
    public static readonly NotificationType[] Types =
    [
        NotificationType.Downtime, NotificationType.ConnectionLost,
        NotificationType.SetupOutput, NotificationType.UnplannedRun
    ];

    public static bool IsEnabled(UserRole role, NotificationType type) => type switch
    {
        NotificationType.ConnectionLost => role == UserRole.Admin,
        NotificationType.SetupOutput or NotificationType.UnplannedRun => role is UserRole.Manager or UserRole.Admin,
        _ => false
    };
}
