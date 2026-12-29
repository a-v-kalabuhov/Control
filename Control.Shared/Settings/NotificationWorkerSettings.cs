namespace Control.Shared.Settings;

/// <summary>MUN-09: параметры фонового обходчика уведомлений.</summary>
public class NotificationWorkerSettings
{
    public const string SectionName = "Notifications";

    /// <summary>Период обхода, секунды.</summary>
    public int PollingIntervalSeconds { get; set; } = 10;

    /// <summary>Сколько минут ТПА должен быть без связи, чтобы о ней уведомить.</summary>
    public int OfflineDelayMinutes { get; set; } = 5;
}
