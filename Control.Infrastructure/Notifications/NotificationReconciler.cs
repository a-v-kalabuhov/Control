using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Control.Core.Entities;
using Control.Core.Enums;
using Control.Core.Interfaces;
using Control.Core.Notifications;
using Control.Infrastructure.Data;
using Control.Shared.Settings;
using Task = System.Threading.Tasks.Task;

namespace Control.Infrastructure.Notifications;

/// <summary>MUN-09: создаёт недостающие уведомления по состоянию цеха и удаляет просроченные.</summary>
public sealed class NotificationReconciler
{
    /// <summary>
    /// Окно загрузки обрывов для группировки: группа длится до 60 с, поэтому начало группы строки моложе 60 с
    /// может быть старше 60 с.
    /// </summary>
    private static readonly TimeSpan GroupRowsAge = TimeSpan.FromSeconds(120);

    private const int TextMaxLength = 500;

    private readonly ControlDbContext _db;
    private readonly NotificationFactsLoader _loader;
    private readonly INotificationSettingsService _settings;
    private readonly IShiftLeadFallbackProvider _fallbackProvider;
    private readonly NotificationWorkerSettings _options;

    public NotificationReconciler(ControlDbContext db, NotificationFactsLoader loader,
        INotificationSettingsService settings, IShiftLeadFallbackProvider fallbackProvider,
        IOptions<NotificationWorkerSettings> options)
    {
        _db = db;
        _loader = loader;
        _settings = settings;
        _fallbackProvider = fallbackProvider;
        _options = options.Value;
    }

    /// <param name="watchStartedAtUtc">С какого момента сервер наблюдает связь с ТПА сам.</param>
    public async Task RunAsync(DateTime nowUtc, DateTime watchStartedAtUtc, CancellationToken ct = default)
    {
        var settings = await _settings.GetAsync(ct);
        var snapshot = await _fallbackProvider.GetAsync(ct);
        var subscriptions = await EnsureSubscriptionsAsync(snapshot.Users.Values, nowUtc, ct);

        var rules = new NotificationRules(settings.HorizonUtc(nowUtc),
            TimeSpan.FromMinutes(_options.OfflineDelayMinutes), watchStartedAtUtc);
        var facts = await _loader.LoadAsync(settings, rules.HorizonUtc, ct);
        var cases = NotificationCaseBuilder.Build(facts, rules, nowUtc);
        var leadId = await _loader.CurrentLeadIdAsync(snapshot, nowUtc, ct);

        // Строки всех пользователей. Отслеживаемые: планировщик меняет в них только IsLead, и EF пишет только его,
        // не затирая одновременное прочтение.
        var keys = cases.Select(c => c.SourceKey).Distinct().ToList();
        var groupRowsFrom = nowUtc - GroupRowsAge;
        var current = await _db.Notifications
            .Where(n => keys.Contains(n.SourceKey)
                        || (n.Type == NotificationType.ConnectionLost && n.CreatedAt >= groupRowsFrom))
            .ToListAsync(ct);

        var plan = NotificationPlanner.Apply(cases, current,
            new NotificationAudience(snapshot.Users, leadId, subscriptions), nowUtc);
        if (!plan.HasChanges)
            return;

        // Названия ТПА и изделия не ограничены по длине: переполнение колонки останавливало бы каждый проход.
        foreach (var notification in plan.Create.Where(n => n.Text.Length > TextMaxLength))
            notification.Text = notification.Text[..TextMaxLength];

        _db.Notifications.AddRange(plan.Create);
        await _db.SaveChangesAsync(ct);
    }

    /// <summary>Удаляет уведомления старше срока хранения; возвращает их число.</summary>
    public async Task<int> CleanupAsync(DateTime nowUtc, CancellationToken ct = default)
    {
        var settings = await _settings.GetAsync(ct);
        var boundary = nowUtc.AddDays(-settings.RetentionDays);
        return await _db.Notifications.Where(n => n.CreatedAt < boundary).ExecuteDeleteAsync(ct);
    }

    /// <summary>
    /// Заводит руководителям недостающие подписки со значениями по роли; включёнными они считаются с этого
    /// момента, поэтому новый руководитель старые случаи не получает.
    /// </summary>
    private async Task<List<NotificationSubscription>> EnsureSubscriptionsAsync(IEnumerable<User> users,
        DateTime nowUtc, CancellationToken ct)
    {
        var subscriptions = await _db.NotificationSubscriptions.AsNoTracking().ToListAsync(ct);
        var existing = subscriptions.Select(s => (s.UserId, s.Type)).ToHashSet();

        var missing = users
            .Where(u => u.IsActive && !string.IsNullOrEmpty(u.UserName)
                        && u.Role is UserRole.Manager or UserRole.Admin)
            .SelectMany(u => SubscriptionDefaults.Types.Select(type => (User: u, Type: type)))
            .Where(p => !existing.Contains((p.User.Id, p.Type)))
            .ToList();
        if (missing.Count == 0)
            return subscriptions;

        var userIds = missing.Select(p => p.User.Id).ToArray();
        var types = missing.Select(p => (int)p.Type).ToArray();
        var enabled = missing.Select(p => SubscriptionDefaults.IsEnabled(p.User.Role, p.Type)).ToArray();

        // ON CONFLICT: пользователь мог одновременно сохранить свою подписку.
        await _db.Database.ExecuteSqlAsync(
            $"""
             INSERT INTO "NotificationSubscriptions" ("UserId", "Type", "IsEnabled", "EnabledAt")
             SELECT s.user_id, s.type, s.is_enabled, {nowUtc}
             FROM unnest({userIds}, {types}, {enabled}) AS s(user_id, type, is_enabled)
             ON CONFLICT DO NOTHING
             """, ct);

        return await _db.NotificationSubscriptions.AsNoTracking().ToListAsync(ct);
    }
}
