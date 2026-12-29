using Control.Core.Enums;
using Control.Core.Notifications;
using FluentAssertions;
using TaskStatus = Control.Core.Enums.TaskStatus;

namespace Control.Tests.Unit.Notifications;

public class NotificationCaseBuilderTests
{
    private static readonly DateTime Now = new(2026, 12, 29, 12, 0, 0, DateTimeKind.Utc);
    private static readonly Guid ImmId = Guid.NewGuid();

    private static NotificationRules Rules(DateTime? horizon = null, DateTime? watchStarted = null) =>
        new(horizon ?? Now.AddDays(-90), TimeSpan.FromMinutes(5), watchStarted ?? Now.AddDays(-1));

    private static NotificationTaskFact TaskFact(TaskStatus status, int plan = 10, int actual = 0,
        DateTime? setupOutputReachedAt = null, string? personnelId = "adj") =>
        new(Guid.NewGuid(), ImmId, status, personnelId,
            IssuedAt: Now.AddHours(-3), SetupStartedAt: Now.AddHours(-2), StartedAt: Now.AddHours(-1),
            PlanQuantity: plan, ActualQuantity: actual, PlanReachedAt: Now.AddMinutes(-10),
            SetupOutputReachedAt: setupOutputReachedAt, ImmName: "ТПА-1", ProductLabel: "Крышка");

    private static NotificationDowntimeFact Downtime(bool planMet = false, bool cycleAfter = false,
        Guid? taskId = null, string? personnelId = "adj", string? product = "Крышка", DateTime? start = null) =>
        new(Guid.NewGuid(), ImmId, taskId, personnelId, start ?? Now.AddMinutes(-20), planMet, cycleAfter, "ТПА-1", product);

    private static IReadOnlyList<NotificationCase> Build(
        NotificationTaskFact[]? tasks = null, NotificationDowntimeFact[]? downtimes = null,
        NotificationOfflineFact[]? offline = null, NotificationUnplannedFact[]? runs = null,
        NotificationRules? rules = null) =>
        NotificationCaseBuilder.Build(
            new NotificationFacts(tasks ?? [], downtimes ?? [], offline ?? [], runs ?? []), rules ?? Rules(), Now);

    [Fact]
    public void Task_issued_goes_to_adjuster_only()
    {
        var task = TaskFact(TaskStatus.Issued);

        var c = Build(tasks: [task]).Should().ContainSingle().Subject;

        c.Should().Be(new NotificationCase(NotificationType.TaskIssued,
            $"issued:{task.TaskId:N}:{task.IssuedAt!.Value.Ticks}", null, ImmId, task.TaskId,
            task.IssuedAt.Value, "ТПА-1 · Крышка", "adj", false, false));
    }

    [Fact]
    public void Task_in_setup_is_not_issued_case() =>
        Build(tasks: [TaskFact(TaskStatus.Setup)]).Should().BeEmpty();

    [Fact]
    public void Plan_reached_goes_to_adjuster_only()
    {
        var task = TaskFact(TaskStatus.InProgress, actual: 10);

        var c = Build(tasks: [task]).Should().ContainSingle().Subject;

        c.Should().Be(new NotificationCase(NotificationType.PlanReached, $"plan:{task.TaskId:N}:10", null, ImmId,
            task.TaskId, task.PlanReachedAt!.Value, "ТПА-1 · Крышка · план 10 шт.", "adj", false, false));
    }

    [Theory]
    [InlineData(TaskStatus.InProgress, 10, 9)]
    [InlineData(TaskStatus.InProgress, 0, 0)]
    [InlineData(TaskStatus.Setup, 10, 10)]
    public void Plan_not_reached_gives_no_case(TaskStatus status, int plan, int actual) =>
        Build(tasks: [TaskFact(status, plan, actual)]).Should().BeEmpty();

    [Fact]
    public void Plan_reached_without_reach_moment_starts_at_task_start()
    {
        var task = TaskFact(TaskStatus.InProgress, actual: 10) with { PlanReachedAt = null };

        Build(tasks: [task]).Single().OccurredAt.Should().Be(task.StartedAt!.Value);
    }

    [Fact]
    public void Raised_plan_changes_key()
    {
        var id = Guid.NewGuid();

        NotificationCaseBuilder.PlanReachedKey(id, 10).Should().NotBe(NotificationCaseBuilder.PlanReachedKey(id, 20));
    }

    [Fact]
    public void Downtime_after_met_plan_skips_adjuster()
    {
        var c = Build(downtimes: [Downtime(planMet: true)]).Single();

        c.AdjusterId.Should().BeNull();
        c.ToLead.Should().BeTrue();
        c.ToManagers.Should().BeTrue();
    }

    [Fact]
    public void Downtime_before_last_counted_cycle_keeps_adjuster()
    {
        var fact = Downtime(planMet: true, cycleAfter: true, taskId: Guid.NewGuid());

        var c = Build(downtimes: [fact]).Single();

        c.Should().Be(new NotificationCase(NotificationType.Downtime, $"downtime:{fact.EventId:N}", fact.EventId,
            ImmId, fact.TaskId, fact.StartTime, "ТПА-1 · Крышка", "adj", true, true));
    }

    [Fact]
    public void Downtime_without_task_goes_to_lead_and_managers()
    {
        var c = Build(downtimes: [Downtime(personnelId: null, product: null)]).Single();

        c.TaskId.Should().BeNull();
        c.AdjusterId.Should().BeNull();
        c.ToLead.Should().BeTrue();
        c.ToManagers.Should().BeTrue();
        c.Text.Should().Be("ТПА-1");
    }

    [Theory]
    [InlineData(null)]
    [InlineData(TaskStatus.Issued)]
    public void Offline_without_active_task_gives_no_case(TaskStatus? status)
    {
        var tasks = status is TaskStatus s ? new[] { TaskFact(s) } : [];

        Build(tasks: tasks, offline: [new(ImmId, Now.AddHours(-1))])
            .Should().NotContain(c => c.Type == NotificationType.ConnectionLost);
    }

    [Theory]
    [InlineData(299, false)]
    [InlineData(300, true)]
    public void Offline_waits_for_delay(int seconds, bool expected) =>
        Build(tasks: [TaskFact(TaskStatus.InProgress)], offline: [new(ImmId, Now.AddSeconds(-seconds))])
            .Should().HaveCount(expected ? 1 : 0);

    [Fact]
    public void Offline_seen_by_server_for_less_than_delay_gives_no_case() =>
        Build(tasks: [TaskFact(TaskStatus.InProgress)], offline: [new(ImmId, Now.AddHours(-1))],
            rules: Rules(watchStarted: Now.AddMinutes(-1))).Should().BeEmpty();

    [Theory]
    [InlineData(TaskStatus.InProgress)]
    [InlineData(TaskStatus.Setup)]
    public void Offline_with_active_task_goes_to_everyone(TaskStatus status)
    {
        var task = TaskFact(status);
        var since = Now.AddMinutes(-30);

        var c = Build(tasks: [task], offline: [new(ImmId, since)]).Single();

        c.Should().Be(new NotificationCase(NotificationType.ConnectionLost, $"offline:{ImmId:N}:{since.Ticks}", null,
            ImmId, task.TaskId, since, "ТПА-1 · Крышка", "adj", true, true));
    }

    [Fact]
    public void Offline_older_than_task_starts_with_task()
    {
        var task = TaskFact(TaskStatus.Setup);

        Build(tasks: [task], offline: [new(ImmId, Now.AddHours(-5))])
            .Single().OccurredAt.Should().Be(task.SetupStartedAt!.Value);
    }

    [Fact]
    public void Setup_without_output_series_gives_no_case() =>
        Build(tasks: [TaskFact(TaskStatus.Setup)]).Should().BeEmpty();

    [Fact]
    public void Setup_output_goes_to_adjuster_and_managers()
    {
        var reached = Now.AddMinutes(-5);
        var task = TaskFact(TaskStatus.Setup, setupOutputReachedAt: reached);

        var c = Build(tasks: [task]).Single();

        c.Should().Be(new NotificationCase(NotificationType.SetupOutput,
            $"setup:{task.TaskId:N}:{task.SetupStartedAt!.Value.Ticks}", null, ImmId, task.TaskId, reached,
            "ТПА-1 · Крышка", "adj", false, true));
    }

    [Fact]
    public void Unplanned_run_goes_to_lead_and_managers()
    {
        var run = new NotificationUnplannedFact(Guid.NewGuid(), ImmId, Now.AddMinutes(-15), "ТПА-1");

        var c = Build(runs: [run]).Single();

        c.Should().Be(new NotificationCase(NotificationType.UnplannedRun, $"unplanned:{run.RunId:N}", run.RunId, ImmId,
            null, run.StartTime, "ТПА-1", null, true, true));
    }

    [Theory]
    [InlineData(NotificationType.TaskIssued)]
    [InlineData(NotificationType.PlanReached)]
    [InlineData(NotificationType.Downtime)]
    [InlineData(NotificationType.ConnectionLost)]
    [InlineData(NotificationType.SetupOutput)]
    [InlineData(NotificationType.UnplannedRun)]
    public void Case_older_than_horizon_is_dropped(NotificationType type)
    {
        NotificationTaskFact[] tasks = type switch
        {
            NotificationType.TaskIssued => [TaskFact(TaskStatus.Issued)],
            NotificationType.PlanReached => [TaskFact(TaskStatus.InProgress, actual: 10)],
            NotificationType.ConnectionLost => [TaskFact(TaskStatus.InProgress)],
            NotificationType.SetupOutput => [TaskFact(TaskStatus.Setup, setupOutputReachedAt: Now.AddMinutes(-5))],
            _ => []
        };
        NotificationDowntimeFact[] downtimes = type == NotificationType.Downtime ? [Downtime()] : [];
        NotificationOfflineFact[] offline = type == NotificationType.ConnectionLost ? [new(ImmId, Now.AddMinutes(-30))] : [];
        NotificationUnplannedFact[] runs = type == NotificationType.UnplannedRun
            ? [new(Guid.NewGuid(), ImmId, Now.AddMinutes(-15), "ТПА-1")]
            : [];
        var occurredAt = Build(tasks, downtimes, offline, runs).Single().OccurredAt;

        Build(tasks, downtimes, offline, runs, Rules(horizon: occurredAt)).Should().ContainSingle();
        Build(tasks, downtimes, offline, runs, Rules(horizon: occurredAt.AddSeconds(1))).Should().BeEmpty();
    }
}
