using Control.Core.DTOs.Notifications;
using Control.Core.Entities;

namespace Control.Core.Notifications;

/// <summary>MUN-09: сворачивает строки одного пользователя в элементы списка.</summary>
public static class NotificationFolding
{
    private const int SummaryMinRows = 3;

    /// <summary>Из скольких строк группа показывается одним элементом.</summary>
    public static bool IsSummary(int rowCount) => rowCount >= SummaryMinRows;

    /// <summary>
    /// Группа от 3 строк — один элемент: Id и CreatedAt первой строки, OccurredAt самый ранний.
    /// Порядок — по Id элемента по убыванию.
    /// </summary>
    public static IReadOnlyList<NotificationItemDto> Fold(IReadOnlyCollection<Notification> rows)
    {
        var groups = rows
            .Where(r => r.GroupKey is not null)
            .GroupBy(r => r.GroupKey!.Value)
            .Where(g => IsSummary(g.Count()))
            .ToDictionary(g => g.Key, g => g.OrderBy(r => r.Id).ToList());

        return rows
            .Where(r => r.GroupKey is null || !groups.ContainsKey(r.GroupKey.Value))
            .Select(Single)
            .Concat(groups.Values.Select(Summary))
            .OrderByDescending(i => i.Id)
            .ToList();
    }

    private static NotificationStatus StatusOf(Notification row) =>
        row.ReadAt is null ? NotificationStatus.New : NotificationStatus.Read;

    private static NotificationItemDto Single(Notification row) => new(row.Id, row.Type, row.Text, row.ImmId,
        row.TaskId, row.SourceId, row.OccurredAt, row.CreatedAt, StatusOf(row), null,
        row.ReadAt is null ? [row.Id] : []);

    private static NotificationItemDto Summary(List<Notification> rows)
    {
        var first = rows[0];
        var unread = rows.Where(r => r.ReadAt is null).Select(r => r.Id).ToList();
        return new NotificationItemDto(first.Id, first.Type, $"Нет связи с {rows.Count} ТПА", first.ImmId,
            null, null, rows.Min(r => r.OccurredAt), first.CreatedAt,
            unread.Count > 0 ? NotificationStatus.New : NotificationStatus.Read,
            rows.Select(r => new NotificationRowDto(r.Id, r.Text, r.ImmId, r.TaskId, StatusOf(r))).ToList(),
            unread);
    }
}
