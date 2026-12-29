using Microsoft.EntityFrameworkCore;
using Control.Core.DTOs.Notifications;
using Control.Core.Enums;
using Control.Core.Interfaces;
using Control.Core.Notifications;
using Control.Infrastructure.Data;
using Task = System.Threading.Tasks.Task;

namespace Control.Infrastructure.Notifications;

/// <summary>MUN-09: чтение уведомлений, отметка прочтения и подписки.</summary>
public sealed class NotificationService : INotificationService
{
    private const int PollMaxItems = 50;

    private readonly ControlDbContext _db;

    public NotificationService(ControlDbContext db) => _db = db;

    public async Task<NotificationPageDto> ListAsync(string userId, NotificationType? type, NotificationStatus? status,
        DateTime? from, DateTime? to, long? cursor, int limit, CancellationToken ct = default)
    {
        var rows = await _db.Notifications.AsNoTracking().Where(n => n.UserId == userId).ToListAsync(ct);
        var items = NotificationFolding.Fold(rows);

        IEnumerable<NotificationItemDto> filtered = items;
        if (cursor is long c)
        {
            // Ищем в нефильтрованном списке: строка могла сменить статус или войти в сводную.
            var last = items.FirstOrDefault(i => i.Id == c || i.Rows?.Any(r => r.Id == c) == true)?.Id ?? c;
            filtered = filtered.Where(i => i.Id < last);
        }

        if (type is not null)
            filtered = filtered.Where(i => i.Type == type);
        if (status is not null)
            filtered = filtered.Where(i => i.Status == status);
        if (from is not null)
            filtered = filtered.Where(i => i.CreatedAt >= from);
        if (to is not null)
            filtered = filtered.Where(i => i.CreatedAt < to);

        // Лишний элемент показывает, есть ли следующая страница.
        var page = filtered.Take(limit + 1).ToList();
        var hasMore = page.Count > limit;
        if (hasMore)
            page.RemoveAt(limit);

        return new NotificationPageDto(page, hasMore ? page[^1].Id : null);
    }

    public async Task<NotificationPollDto> PollAsync(string userId, long? afterId, CancellationToken ct = default)
    {
        var own = _db.Notifications.AsNoTracking().Where(n => n.UserId == userId);

        // LastId берётся первым и ограничивает выборку: строка, созданная между запросами, придёт следующим опросом.
        var lastId = await own.MaxAsync(n => (long?)n.Id, ct) ?? 0;

        // Непрочитанные строки и их группы целиком: размер группы считается по всем строкам.
        var unreadGroups = own.Where(n => n.ReadAt == null && n.GroupKey != null).Select(n => n.GroupKey);
        var rows = await own
            .Where(n => n.Id <= lastId && (n.ReadAt == null || unreadGroups.Contains(n.GroupKey)))
            .ToListAsync(ct);
        var unread = NotificationFolding.Fold(rows).Where(i => i.Status == NotificationStatus.New).ToList();

        var fresh = afterId is long after
            ? unread.Where(i => i.Rows?.Any(r => r.Id > after) ?? i.Id > after).Take(PollMaxItems).ToList()
            : [];

        return new NotificationPollDto(unread.Count, lastId, fresh);
    }

    public async Task<bool> MarkReadAsync(string userId, long id, CancellationToken ct = default)
    {
        var own = _db.Notifications.Where(n => n.UserId == userId);
        var row = await own.Where(n => n.Id == id).Select(n => new { n.GroupKey }).FirstOrDefaultAsync(ct);
        if (row is null)
            return false;

        var groupKey = row.GroupKey;
        var isSummary = groupKey is not null
                        && NotificationFolding.IsSummary(await own.CountAsync(n => n.GroupKey == groupKey, ct));
        var target = isSummary ? own.Where(n => n.GroupKey == groupKey) : own.Where(n => n.Id == id);

        var now = DateTime.UtcNow;
        await target
            .Where(n => n.ReadAt == null)
            .ExecuteUpdateAsync(s => s
                .SetProperty(n => n.ReadAt, now)
                .SetProperty(n => n.ReadAsLead, n => n.IsLead), ct);
        return true;
    }

    public async Task<IReadOnlyList<NotificationSubscriptionDto>> GetSubscriptionsAsync(string userId, UserRole role,
        CancellationToken ct = default)
    {
        var saved = await _db.NotificationSubscriptions.AsNoTracking()
            .Where(s => s.UserId == userId)
            .ToDictionaryAsync(s => s.Type, s => s.IsEnabled, ct);

        return SubscriptionDefaults.Types
            .Select(type => new NotificationSubscriptionDto(type,
                saved.TryGetValue(type, out var isEnabled) ? isEnabled : SubscriptionDefaults.IsEnabled(role, type)))
            .ToList();
    }

    public async Task SetSubscriptionAsync(string userId, NotificationType type, bool isEnabled,
        CancellationToken ct = default)
    {
        var now = DateTime.UtcNow;
        var typeValue = (int)type;

        // ON CONFLICT: строку может одновременно создать обходчик. EnabledAt меняется только при выкл. → вкл.
        await _db.Database.ExecuteSqlAsync(
            $"""
             INSERT INTO "NotificationSubscriptions" AS s ("UserId", "Type", "IsEnabled", "EnabledAt")
             VALUES ({userId}, {typeValue}, {isEnabled}, {now})
             ON CONFLICT ("UserId", "Type") DO UPDATE SET
                 "IsEnabled" = excluded."IsEnabled",
                 "EnabledAt" = CASE WHEN excluded."IsEnabled" AND NOT s."IsEnabled"
                                    THEN excluded."EnabledAt" ELSE s."EnabledAt" END
             """, ct);
    }
}
