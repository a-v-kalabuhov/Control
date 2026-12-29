namespace Control.Core.Enums;

/// <summary>Событие цеха, о котором создаётся личное уведомление (MUN-09). Значения хранятся в БД.</summary>
public enum NotificationType
{
    TaskIssued = 1,
    PlanReached = 2,
    Downtime = 3,
    ConnectionLost = 4,
    SetupOutput = 5,
    UnplannedRun = 6
}
