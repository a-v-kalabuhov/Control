using TaskStatus = Control.Core.Enums.TaskStatus;

namespace Control.Core.Notifications;

// MUN-09: состояние цеха, из которого выводятся случаи уведомлений. Все DateTime — UTC.

/// <summary>Задание; <see cref="SetupOutputReachedAt"/> — конец цикла, на котором серия в наладке набрала порог.</summary>
public sealed record NotificationTaskFact(Guid TaskId, Guid ImmId, TaskStatus Status, string? PersonnelId,
    DateTime? IssuedAt, DateTime? SetupStartedAt, DateTime? StartedAt, int PlanQuantity, int ActualQuantity,
    DateTime? PlanReachedAt, DateTime? SetupOutputReachedAt, string ImmName, string ProductLabel);

/// <summary>Авто-простой без причины.</summary>
public sealed record NotificationDowntimeFact(Guid EventId, Guid ImmId, Guid? TaskId, string? PersonnelId,
    DateTime StartTime, bool PlanMet, bool HasCountedCycleAfterStart, string ImmName, string? ProductLabel);

/// <summary>ТПА в <c>Offline</c> с момента <see cref="SinceUtc"/>.</summary>
public sealed record NotificationOfflineFact(Guid ImmId, DateTime SinceUtc);

/// <summary>Эпизод работы без задания, не назначенный к заданию.</summary>
public sealed record NotificationUnplannedFact(Guid RunId, Guid ImmId, DateTime StartTime, string ImmName);

public sealed record NotificationFacts(IReadOnlyList<NotificationTaskFact> Tasks,
    IReadOnlyList<NotificationDowntimeFact> Downtimes, IReadOnlyList<NotificationOfflineFact> Offline,
    IReadOnlyList<NotificationUnplannedFact> UnplannedRuns);
