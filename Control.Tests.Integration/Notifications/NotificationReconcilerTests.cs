using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Control.Core.Entities;
using Control.Core.Enums;
using Control.Infrastructure.Data;
using Control.Infrastructure.Notifications;
using Control.Infrastructure.Services;
using Control.Shared.Settings;
using Control.Tests.Integration.Infrastructure;
using Xunit;
using Task = System.Threading.Tasks.Task;
using TaskStatus = Control.Core.Enums.TaskStatus;

namespace Control.Tests.Integration.Notifications;

[Collection("Integration")]
public class NotificationReconcilerTests : IClassFixture<IntegrationTestFactory>, IAsyncLifetime
{
    private readonly IntegrationTestFactory _factory;
    private readonly NotificationTestData _data;

    public NotificationReconcilerTests(IntegrationTestFactory factory)
    {
        _factory = factory;
        _data = new NotificationTestData(factory);
    }

    public Task InitializeAsync() => _data.ResetSettingsAsync();

    public Task DisposeAsync() => Task.CompletedTask;

    private static DateTime Ago(int minutes) => DateTime.UtcNow.AddMinutes(-minutes);

    private Task<string> AdjusterAsync() => _data.UserAsync(UserRole.Adjuster);

    private Task UpdateTaskAsync(Guid taskId, Action<ShiftTask> change) => _data.DbAsync(async db =>
    {
        change(await db.ShiftTasks.SingleAsync(t => t.Id == taskId));
        await db.SaveChangesAsync();
    });

    [Fact]
    public async Task IssuedTask_GivesOneRowToAdjuster()
    {
        var adjuster = await AdjusterAsync();
        var task = await _data.TaskAsync(TaskStatus.Issued, adjuster);

        await _data.RunAsync();
        await _data.RunAsync();

        var row = (await _data.RowsAsync(adjuster)).Should().ContainSingle().Subject;
        row.Type.Should().Be(NotificationType.TaskIssued);
        row.TaskId.Should().Be(task.Id);
        row.Text.Should().Contain($"ТПА-{task.ImmId:N}").And.Contain("TYPE-TEST.0 По умолчанию");
    }

    [Fact]
    public async Task SetupAndCancel_DoNotRepeat_ReassignNotifiesNewAdjuster()
    {
        var adjuster = await AdjusterAsync();
        var other = await AdjusterAsync();
        var task = await _data.TaskAsync(TaskStatus.Issued, adjuster);
        await _data.RunAsync();
        var before = (await _data.RowsAsync(adjuster)).Single();

        await UpdateTaskAsync(task.Id, t => t.StartSetup());
        await _data.RunAsync();
        (await _data.RowsAsync(adjuster)).Should().ContainSingle().Which.Should().BeEquivalentTo(before);

        await UpdateTaskAsync(task.Id, t => t.CancelSetup());
        await _data.RunAsync();
        (await _data.RowsAsync(adjuster)).Should().ContainSingle();

        await UpdateTaskAsync(task.Id, t => t.AssignPersonnel(other));
        await _data.RunAsync();
        (await _data.RowsAsync(other)).Should().ContainSingle();
    }

    [Fact]
    public async Task PlanReached_NewPlanGivesNewRow()
    {
        var adjuster = await AdjusterAsync();
        var task = await _data.TaskAsync(TaskStatus.InProgress, adjuster, plan: 10, actual: 10);
        var start = Ago(40);
        await _data.CyclesAsync(task, start, 10);

        await _data.RunAsync();
        var first = (await _data.RowsAsync(adjuster)).Should().ContainSingle().Subject;
        first.Type.Should().Be(NotificationType.PlanReached);
        first.OccurredAt.Should().BeCloseTo(start.AddMinutes(10), TimeSpan.FromMilliseconds(1));

        await UpdateTaskAsync(task.Id, t => t.AddPlannedQuantity(10));
        await _data.RunAsync();
        (await _data.RowsAsync(adjuster)).Should().ContainSingle();

        await _data.CyclesAsync(task, Ago(20), 10);
        await UpdateTaskAsync(task.Id, t => t.ActualQuantity = 20);
        await _data.RunAsync();
        var rows = await _data.RowsAsync(adjuster);
        rows.Should().HaveCount(2);
        rows.Select(r => r.SourceKey).Should().OnlyHaveUniqueItems();
    }

    [Fact]
    public async Task AutoDowntimeWithoutReason_GivesAdjusterAndManager()
    {
        var adjuster = await AdjusterAsync();
        var manager = await _data.SubscribedAsync();
        var task = await _data.TaskAsync(TaskStatus.InProgress, adjuster);
        var downtime = await _data.DowntimeAsync(task, Ago(20));

        await _data.RunAsync();

        foreach (var user in new[] { adjuster, manager })
        {
            var row = (await _data.RowsAsync(user)).Should().ContainSingle(n => n.ImmId == task.ImmId).Subject;
            row.Type.Should().Be(NotificationType.Downtime);
            row.SourceId.Should().Be(downtime.Id);
        }
    }

    [Fact]
    public async Task ManualDowntimeAndDowntimeWithReason_GiveNothing()
    {
        var adjuster = await AdjusterAsync();
        var manager = await _data.SubscribedAsync();
        var reason = new DowntimeReason { Name = $"Причина {Guid.NewGuid():N}", Type = "Planned", IsActive = true };
        await _data.AddAsync(reason);
        var manual = await _data.TaskAsync(TaskStatus.InProgress, adjuster);
        var explained = await _data.TaskAsync(TaskStatus.InProgress, adjuster);
        await _data.DowntimeAsync(manual, Ago(20), isAuto: false);
        await _data.DowntimeAsync(explained, Ago(20), reasonId: reason.Id);

        await _data.RunAsync();

        (await _data.RowsAsync(adjuster)).Should().BeEmpty();
        (await _data.RowsAsync(manager)).Should()
            .NotContain(n => n.ImmId == manual.ImmId || n.ImmId == explained.ImmId);
    }

    [Fact]
    public async Task FinishedDowntime_OnCompletedTask_StillNotifiesAdjuster()
    {
        var adjuster = await AdjusterAsync();
        var task = await _data.TaskAsync(TaskStatus.Completed, adjuster);
        await _data.DowntimeAsync(task, Ago(40), end: Ago(20));

        await _data.RunAsync();

        (await _data.RowsAsync(adjuster)).Should().ContainSingle()
            .Which.Type.Should().Be(NotificationType.Downtime);
    }

    [Theory]
    [InlineData(null)]
    [InlineData(0)]
    public async Task DowntimeAfterDonePlan_SkipsAdjuster(int? goodAfterStart)
    {
        var adjuster = await AdjusterAsync();
        var manager = await _data.SubscribedAsync();
        var task = await _data.TaskAsync(TaskStatus.Completed, adjuster, plan: 10, actual: 10);
        await _data.CyclesAsync(task, Ago(60), 10);
        // Наладочный цикл без годных после начала простоя засчитанным не считается.
        if (goodAfterStart is int good)
            await _data.CyclesAsync(task, Ago(10), 1, setupGood: good);
        await _data.DowntimeAsync(task, Ago(30));

        await _data.RunAsync();

        (await _data.RowsAsync(adjuster)).Should().BeEmpty();
        (await _data.RowsAsync(manager)).Should().ContainSingle(n => n.ImmId == task.ImmId);
    }

    [Fact]
    public async Task DowntimeAfterDonePlan_WithLaterCountedCycle_NotifiesAdjuster()
    {
        var adjuster = await AdjusterAsync();
        var task = await _data.TaskAsync(TaskStatus.Completed, adjuster, plan: 10, actual: 11);
        await _data.DowntimeAsync(task, Ago(30));
        await _data.CyclesAsync(task, Ago(10), 1);

        await _data.RunAsync();

        (await _data.RowsAsync(adjuster)).Should().ContainSingle();
    }

    [Fact]
    public async Task Offline_WithTaskOnly()
    {
        var adjuster = await AdjusterAsync();
        var manager = await _data.SubscribedAsync();
        var task = await _data.TaskAsync(TaskStatus.InProgress, adjuster);
        await _data.OfflineAsync(task.ImmId, Ago(6));
        var idle = await _factory.CreateFreshImmAsync();
        await _data.OfflineAsync(idle, Ago(6));

        await _data.RunAsync();

        (await _data.RowsAsync(adjuster)).Should().ContainSingle()
            .Which.Type.Should().Be(NotificationType.ConnectionLost);
        (await _data.RowsAsync(manager)).Should().NotContain(n => n.ImmId == idle);
    }

    [Fact]
    public async Task Restart_CreatesNoNewOffline_AndKeepsExisting()
    {
        var adjuster = await AdjusterAsync();
        var seen = await _data.TaskAsync(TaskStatus.InProgress, adjuster);
        await _data.OfflineAsync(seen.ImmId, Ago(10));
        await _data.RunAsync();
        (await _data.RowsAsync(adjuster)).Should().ContainSingle();

        var unseen = await _data.TaskAsync(TaskStatus.InProgress, adjuster);
        await _data.OfflineAsync(unseen.ImmId, Ago(10));
        await _data.RunAsync(watchStartedAtUtc: DateTime.UtcNow.AddSeconds(-10));

        (await _data.RowsAsync(adjuster)).Should().ContainSingle().Which.ImmId.Should().Be(seen.ImmId);

        await _data.RunAsync();
        (await _data.RowsAsync(adjuster)).Should().HaveCount(2)
            .And.ContainSingle(n => n.ImmId == seen.ImmId);
    }

    [Fact]
    public async Task SetupOutput_SeriesReachesThreshold()
    {
        var adjuster = await AdjusterAsync();
        var manager = await _data.SubscribedAsync();
        var longRun = await _data.TaskAsync(TaskStatus.Setup, adjuster);
        await _data.CyclesAsync(longRun, Ago(40), 31, setupGood: 0);
        var shortRun = await _data.TaskAsync(TaskStatus.Setup, adjuster);
        await _data.CyclesAsync(shortRun, Ago(40), 20, setupGood: 0);

        await _data.RunAsync();

        foreach (var user in new[] { adjuster, manager })
        {
            var rows = (await _data.RowsAsync(user)).Where(n => n.ImmId == longRun.ImmId || n.ImmId == shortRun.ImmId);
            rows.Should().ContainSingle().Which.ImmId.Should().Be(longRun.ImmId);
        }

        // Момент берётся из уже созданной строки: поднятый порог не меняет случай.
        await _data.ResetSettingsAsync(thresholdMinutes: 240);
        var late = await _data.SubscribedAsync();
        await _data.RunAsync();

        (await _data.RowsAsync(adjuster)).Should().ContainSingle(n => n.ImmId == longRun.ImmId);
        (await _data.RowsAsync(late)).Should().ContainSingle(n => n.ImmId == longRun.ImmId)
            .Which.Type.Should().Be(NotificationType.SetupOutput);
    }

    [Fact]
    public async Task SetupOutput_AfterCancel_NeedsNewSeries()
    {
        var adjuster = await AdjusterAsync();
        var task = await _data.TaskAsync(TaskStatus.Setup, adjuster);
        await _data.CyclesAsync(task, Ago(100), 31, setupGood: 0);
        await _data.RunAsync();
        (await _data.RowsAsync(adjuster)).Should().ContainSingle(n => n.Type == NotificationType.SetupOutput);

        // Отмена и новое начало наладки: прежние циклы в серию не входят.
        await UpdateTaskAsync(task.Id, t => t.SetupStartedAt = Ago(45));
        await _data.RunAsync();
        (await _data.RowsAsync(adjuster)).Should().ContainSingle(n => n.Type == NotificationType.SetupOutput);

        await _data.CyclesAsync(task, Ago(40), 31, setupGood: 0);
        await _data.RunAsync();
        (await _data.RowsAsync(adjuster)).Where(n => n.Type == NotificationType.SetupOutput).Should().HaveCount(2);
    }

    [Fact]
    public async Task UnplannedRun_NotifiesManagerUntilAssigned()
    {
        var manager = await _data.SubscribedAsync();
        var task = await _data.TaskAsync(TaskStatus.InProgress, adjusterId: null);
        var open = new UnplannedRun { ImmId = await _factory.CreateFreshImmAsync(), StartTime = Ago(20) };
        var assigned = new UnplannedRun
        {
            ImmId = await _factory.CreateFreshImmAsync(), StartTime = Ago(20), AssignedTaskId = task.Id
        };
        var closed = new UnplannedRun
        {
            ImmId = await _factory.CreateFreshImmAsync(), StartTime = Ago(20), ClosedAt = Ago(5)
        };
        await _data.AddAsync(open, assigned, closed);

        await _data.RunAsync();

        var rows = await _data.RowsAsync(manager);
        rows.Should().ContainSingle(n => n.SourceId == open.Id).Which.Type.Should().Be(NotificationType.UnplannedRun);
        rows.Should().ContainSingle(n => n.SourceId == closed.Id);
        rows.Should().NotContain(n => n.SourceId == assigned.Id);
    }

    [Fact]
    public async Task ReadDuringPass_IsNotOverwritten()
    {
        var adjuster = await AdjusterAsync();
        await _data.TaskAsync(TaskStatus.Issued, adjuster);
        await _data.RunAsync();
        // Проход должен изменить строку: получатель не старший.
        await _data.DbAsync(db => db.Notifications.Where(n => n.UserId == adjuster)
            .ExecuteUpdateAsync(s => s.SetProperty(n => n.IsLead, true)));
        var readAt = new DateTime(2026, 12, 1, 10, 0, 0, DateTimeKind.Utc);

        await RunWithHookAsync(() => _data.DbAsync(db => db.Notifications.Where(n => n.UserId == adjuster)
            .ExecuteUpdateAsync(s => s.SetProperty(n => n.ReadAt, readAt))));

        var row = (await _data.RowsAsync(adjuster)).Single();
        row.IsLead.Should().BeFalse();
        row.ReadAt.Should().Be(readAt);
    }

    [Fact]
    public async Task DuplicateInsert_FailsOnlyThatPass()
    {
        var adjuster = await AdjusterAsync();
        var task = await _data.TaskAsync(TaskStatus.Issued, adjuster);

        var pass = () => RunWithHookAsync(async () =>
        {
            using var scope = _factory.Services.CreateScope();
            await scope.ServiceProvider.GetRequiredService<NotificationReconciler>()
                .RunAsync(DateTime.UtcNow, DateTime.UtcNow);
        });

        await pass.Should().ThrowAsync<DbUpdateException>();
        await _data.RunAsync();

        (await _data.RowsAsync(adjuster)).Should().ContainSingle(n => n.TaskId == task.Id);
    }

    [Fact]
    public async Task CasesFromAndRetention_CutOldCases()
    {
        var adjuster = await AdjusterAsync();
        var task = await _data.TaskAsync(TaskStatus.InProgress, adjuster);
        await _data.DowntimeAsync(task, Ago(60));

        await _data.ResetSettingsAsync(casesFrom: DateTime.UtcNow);
        await _data.RunAsync();
        (await _data.RowsAsync(adjuster)).Should().BeEmpty();

        var old = await _data.TaskAsync(TaskStatus.InProgress, adjuster);
        await _data.DowntimeAsync(old, DateTime.UtcNow.AddDays(-2));
        await _data.ResetSettingsAsync(retentionDays: 1);
        await _data.RunAsync();
        (await _data.RowsAsync(adjuster)).Should().ContainSingle().Which.ImmId.Should().Be(task.ImmId);
    }

    [Fact]
    public async Task Cleanup_RemovesRowsOlderThanRetention()
    {
        var adjuster = await AdjusterAsync();
        var immId = await _factory.CreateFreshImmAsync();
        Notification Row(int days) => new()
        {
            UserId = adjuster, Type = NotificationType.Downtime, SourceKey = $"cleanup:{days}", ImmId = immId,
            Text = "x", OccurredAt = DateTime.UtcNow.AddDays(-days), CreatedAt = DateTime.UtcNow.AddDays(-days)
        };
        await _data.AddAsync(Row(91), Row(89));

        using var scope = _factory.Services.CreateScope();
        await scope.ServiceProvider.GetRequiredService<NotificationReconciler>().CleanupAsync(DateTime.UtcNow);

        (await _data.RowsAsync(adjuster)).Should().ContainSingle().Which.SourceKey.Should().Be("cleanup:89");
    }

    [Fact]
    public async Task Subscriptions_CreatedOnceWithRoleDefaults()
    {
        var admin = await _data.UserAsync(UserRole.Admin);
        var manager = await _data.UserAsync(UserRole.Manager);
        Task<List<NotificationSubscription>> LoadAsync(string userId) => _data.DbAsync(db =>
            db.NotificationSubscriptions.AsNoTracking().Where(s => s.UserId == userId).OrderBy(s => s.Type)
                .ToListAsync());

        await _data.RunAsync();
        var first = await LoadAsync(admin);
        await _data.RunAsync();

        first.Should().HaveCount(4);
        first.Single(s => s.Type == NotificationType.ConnectionLost).IsEnabled.Should().BeTrue();
        (await LoadAsync(manager)).Should().HaveCount(4)
            .And.ContainSingle(s => s.Type == NotificationType.ConnectionLost && !s.IsEnabled);
        (await LoadAsync(admin)).Should().BeEquivalentTo(first);
    }

    /// <summary>Проход, перед записью которого выполняется <paramref name="beforeSave"/>.</summary>
    private async Task RunWithHookAsync(Func<Task> beforeSave)
    {
        using var scope = _factory.Services.CreateScope();
        var connection = scope.ServiceProvider.GetRequiredService<ControlDbContext>().Database.GetConnectionString();
        await using var db = new ControlDbContext(new DbContextOptionsBuilder<ControlDbContext>()
            .UseNpgsql(connection)
            .AddInterceptors(new BeforeSave(beforeSave))
            .Options);

        var reconciler = new NotificationReconciler(db,
            new NotificationFactsLoader(db, new FactoryClock(db), Options.Create(new DowntimeSettings())),
            new NotificationSettingsService(db), new ShiftLeadFallbackProvider(db),
            Options.Create(new NotificationWorkerSettings()));
        await reconciler.RunAsync(DateTime.UtcNow, DateTime.UtcNow);
    }

    private sealed class BeforeSave(Func<Task> action) : SaveChangesInterceptor
    {
        public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData,
            InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            await action();
            return result;
        }
    }
}
