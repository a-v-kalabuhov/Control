using Control.Core.Enums;

namespace Control.Core.Entities;

/// <summary>
/// Личное уведомление (MUN-09): один случай — одна строка на получателя.
/// Статусов два: «Новое» (<see cref="ReadAt"/> пуст) и «Прочитано».
/// </summary>
public class Notification
{
    /// <summary>Растёт в порядке появления: клиент получает новые по <c>afterId</c>.</summary>
    public long Id { get; set; }
    public string UserId { get; set; } = string.Empty;
    public NotificationType Type { get; set; }
    /// <summary>Ключ случая: вместе с <see cref="UserId"/> уникален.</summary>
    public string SourceKey { get; set; } = string.Empty;
    /// <summary>Id простоя или эпизода работы без задания; без внешнего ключа.</summary>
    public Guid? SourceId { get; set; }
    public Guid ImmId { get; set; }
    public Guid? TaskId { get; set; }
    public string Text { get; set; } = string.Empty;
    /// <summary>Группа одновременных обрывов; только для <see cref="NotificationType.ConnectionLost"/>.</summary>
    public Guid? GroupKey { get; set; }
    /// <summary>Начало случая.</summary>
    public DateTime OccurredAt { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime? ReadAt { get; set; }
    /// <summary>Получатель сейчас старший смены по этому случаю.</summary>
    public bool IsLead { get; set; }
    /// <summary>Прочитано, когда получатель был старшим.</summary>
    public bool ReadAsLead { get; set; }
}
