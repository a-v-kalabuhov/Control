using Control.Core.Entities;
using Control.Core.Enums;

namespace Control.Core.Notifications;

/// <summary>Кому можно отправить: пользователи по Id, старший текущей смены и подписки руководителей.</summary>
public sealed record NotificationAudience(IReadOnlyDictionary<string, User> Users, string? CurrentLeadId,
    IReadOnlyCollection<NotificationSubscription> Subscriptions);

public sealed record NotificationPlan(IReadOnlyList<Notification> Create, bool HasChanges);

/// <summary>MUN-09: сверяет случаи с уже созданными уведомлениями.</summary>
public static class NotificationPlanner
{
    private static readonly TimeSpan GroupWindow = TimeSpan.FromSeconds(60);

    /// <summary>
    /// <paramref name="current"/> — строки всех пользователей с ключами случаев и все ConnectionLost моложе 120 с:
    /// группа длится до 60 с, и начало группы строки моложе 60 с может быть старше, а случай первой строки — уже
    /// исчезнуть. Меняет в них только <see cref="Notification.IsLead"/> (остальное может одновременно меняться
    /// прочтением); новые возвращает в <see cref="NotificationPlan.Create"/>.
    /// </summary>
    public static NotificationPlan Apply(IReadOnlyCollection<NotificationCase> cases,
        IReadOnlyCollection<Notification> current, NotificationAudience audience, DateTime nowUtc)
    {
        var rowsByKey = current.ToLookup(n => n.SourceKey);
        var taken = current.Select(n => (n.UserId, n.SourceKey)).ToHashSet();
        var groups = new Dictionary<string, Guid>();
        var create = new List<Notification>();
        var leadChanged = false;

        foreach (var c in cases)
        {
            var rows = rowsByKey[c.SourceKey];

            foreach (var row in rows)
            {
                var isLead = IsLead(c, row.UserId, audience);
                if (row.IsLead == isLead)
                    continue;

                row.IsLead = isLead;
                leadChanged = true;
            }

            foreach (var userId in Recipients(c, rows, audience))
            {
                if (!taken.Add((userId, c.SourceKey)))
                    continue;

                create.Add(new Notification
                {
                    UserId = userId,
                    Type = c.Type,
                    SourceKey = c.SourceKey,
                    SourceId = c.SourceId,
                    ImmId = c.ImmId,
                    TaskId = c.TaskId,
                    Text = c.Text,
                    GroupKey = c.Type == NotificationType.ConnectionLost ? GroupFor(userId, current, groups, nowUtc) : null,
                    OccurredAt = c.OccurredAt,
                    CreatedAt = nowUtc,
                    IsLead = IsLead(c, userId, audience)
                });
            }
        }

        return new NotificationPlan(create, create.Count > 0 || leadChanged);
    }

    private static bool IsLead(NotificationCase c, string userId, NotificationAudience audience) =>
        c.ToLead && userId == audience.CurrentLeadId;

    private static IEnumerable<string> Recipients(NotificationCase c, IEnumerable<Notification> rows,
        NotificationAudience audience)
    {
        if (c.AdjusterId is not null && Usable(c.AdjusterId, audience)?.Role == UserRole.Adjuster)
            yield return c.AdjusterId;

        // Прочитанное старшим дальше не передаётся. Старший с ролью Manager получает только по подписке.
        if (c.ToLead && audience.CurrentLeadId is string leadId
                     && Usable(leadId, audience)?.Role == UserRole.ShiftLead
                     && !rows.Any(r => r.ReadAsLead))
            yield return leadId;

        if (!c.ToManagers)
            yield break;

        foreach (var subscription in audience.Subscriptions)
        {
            if (subscription.Type == c.Type && subscription.IsEnabled && c.OccurredAt >= subscription.EnabledAt
                && Usable(subscription.UserId, audience)?.Role is UserRole.Manager or UserRole.Admin)
                yield return subscription.UserId;
        }
    }

    /// <summary>Активный пользователь с логином.</summary>
    private static User? Usable(string userId, NotificationAudience audience) =>
        audience.Users.TryGetValue(userId, out var user) && user.IsActive && !string.IsNullOrEmpty(user.UserName)
            ? user
            : null;

    /// <summary>Группа обрывов получателя, начатая не раньше 60 с назад, иначе новая; одна на проход.</summary>
    private static Guid GroupFor(string userId, IEnumerable<Notification> current, Dictionary<string, Guid> groups,
        DateTime nowUtc)
    {
        if (groups.TryGetValue(userId, out var key))
            return key;

        var recent = current
            .Where(n => n.UserId == userId && n.Type == NotificationType.ConnectionLost && n.GroupKey is not null)
            .GroupBy(n => n.GroupKey!.Value)
            .Select(g => (Key: g.Key, StartedAt: g.Min(n => n.CreatedAt)))
            .Where(g => nowUtc - g.StartedAt <= GroupWindow)
            .OrderByDescending(g => g.StartedAt)
            .FirstOrDefault();

        // FirstOrDefault пустой последовательности даёт Guid.Empty.
        key = recent.Key == Guid.Empty ? Guid.NewGuid() : recent.Key;
        groups[userId] = key;
        return key;
    }
}
