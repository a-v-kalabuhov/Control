using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Control.Core.Constants;
using Control.Core.Entities;
using Control.Core.Enums;
using Control.Core.Notifications;
using Control.Infrastructure.Data;
using Control.Infrastructure.Notifications;
using Control.Tests.Integration.Infrastructure;
using Task = System.Threading.Tasks.Task;
using TaskStatus = Control.Core.Enums.TaskStatus;

namespace Control.Tests.Integration.Notifications;

/// <summary>Сид и проход сверки для тестов уведомлений. База общая на класс: проверять только свои строки.</summary>
internal sealed class NotificationTestData(IntegrationTestFactory factory)
{
    public async Task<T> DbAsync<T>(Func<ControlDbContext, Task<T>> action)
    {
        using var scope = factory.Services.CreateScope();
        return await action(scope.ServiceProvider.GetRequiredService<ControlDbContext>());
    }

    public async Task DbAsync(Func<ControlDbContext, Task> action)
    {
        using var scope = factory.Services.CreateScope();
        await action(scope.ServiceProvider.GetRequiredService<ControlDbContext>());
    }

    public Task AddAsync(params object[] entities) => DbAsync(async db =>
    {
        db.AddRange(entities);
        await db.SaveChangesAsync();
    });

    /// <summary>Проход обходчика в своём scope. По умолчанию сервер «наблюдает» связь уже час.</summary>
    public async Task RunAsync(DateTime? watchStartedAtUtc = null)
    {
        using var scope = factory.Services.CreateScope();
        var now = DateTime.UtcNow;
        await scope.ServiceProvider.GetRequiredService<NotificationReconciler>()
            .RunAsync(now, watchStartedAtUtc ?? now.AddHours(-1));
    }

    /// <summary>Настройки по умолчанию и без CasesFrom: эталонная БД иначе отсекает прошлые данные.</summary>
    public Task ResetSettingsAsync(DateTime? casesFrom = null, int retentionDays = 90, int thresholdMinutes = 30) =>
        DbAsync(db => db.NotificationSettings.ExecuteUpdateAsync(s => s
            .SetProperty(x => x.CasesFrom, casesFrom)
            .SetProperty(x => x.RetentionDays, retentionDays)
            .SetProperty(x => x.SetupOutputThresholdMinutes, thresholdMinutes)));

    public async Task<string> UserAsync(UserRole role, DateTime? createdAt = null)
    {
        var name = $"u{Guid.NewGuid():N}";
        var user = new User
        {
            UserName = name,
            NormalizedUserName = name.ToUpperInvariant(),
            FullName = name,
            Role = role,
            CreatedAt = createdAt ?? DateTime.UtcNow
        };
        await AddAsync(user);
        return user.Id;
    }

    /// <summary>Руководитель с давно включённой подпиской на все виды: иначе прошлые случаи ему не положены.</summary>
    public async Task<string> SubscribedAsync(UserRole role = UserRole.Manager, DateTime? createdAt = null)
    {
        var id = await UserAsync(role, createdAt);
        await AddAsync(SubscriptionDefaults.Types.Select(type => (object)new NotificationSubscription
        {
            UserId = id, Type = type, IsEnabled = true, EnabledAt = DateTime.UtcNow.AddDays(-60)
        }).ToArray());
        return id;
    }

    public async Task<ShiftTask> TaskAsync(TaskStatus status, string? adjusterId, int plan = 10, int actual = 0,
        Guid? immId = null)
    {
        var now = DateTime.UtcNow;
        var task = new ShiftTask
        {
            ImmId = immId ?? await factory.CreateFreshImmAsync(),
            MoldId = factory.TestMoldId,
            ProductId = factory.TestProductId,
            PersonnelId = adjusterId,
            PlanQuantity = plan,
            ActualQuantity = actual,
            Cavities = 1,
            Status = status,
            PlannedDate = DateOnly.FromDateTime(now),
            PlannedFullCycleSeconds = 60,
            IssuedAt = now.AddHours(-3),
            SetupStartedAt = status is TaskStatus.Setup or TaskStatus.InProgress ? now.AddHours(-2) : null,
            StartedAt = status == TaskStatus.InProgress ? now.AddHours(-1) : null
        };
        await AddAsync(task);
        return task;
    }

    /// <summary>Успешные циклы по минуте подряд, начиная с <paramref name="start"/>.</summary>
    public Task CyclesAsync(ShiftTask task, DateTime start, int count, int? setupGood = null) =>
        AddAsync(Enumerable.Range(0, count).Select(i => (object)new ImmCycle
        {
            ImmId = task.ImmId,
            TaskId = task.Id,
            StartTime = start.AddMinutes(i),
            EndTime = start.AddMinutes(i + 1),
            DurationSeconds = 60,
            IsSuccessful = true,
            Cavities = 1,
            SetupGoodQuantity = setupGood
        }).ToArray());

    public async Task<Event> DowntimeAsync(ShiftTask task, DateTime start, DateTime? end = null, bool isAuto = true,
        Guid? reasonId = null)
    {
        var downtime = new Event
        {
            ImmId = task.ImmId,
            TaskId = task.Id,
            EventType = EventType.Downtime,
            StartTime = start,
            EndTime = end,
            IsAuto = isAuto,
            ReasonId = reasonId
        };
        await AddAsync(downtime);
        return downtime;
    }

    public Task OfflineAsync(Guid immId, DateTime since) =>
        AddAsync(new ImmStatusHistory { ImmId = immId, Status = ImmStatus.Offline, ChangedAt = since });

    public Task<List<Notification>> RowsAsync(string userId) => DbAsync(db =>
        db.Notifications.AsNoTracking().Where(n => n.UserId == userId).OrderBy(n => n.Id).ToListAsync());
}
