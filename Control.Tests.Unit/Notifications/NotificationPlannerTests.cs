using Control.Core.Entities;
using Control.Core.Enums;
using Control.Core.Notifications;
using FluentAssertions;

namespace Control.Tests.Unit.Notifications;

public class NotificationPlannerTests
{
    private static readonly DateTime Now = new(2026, 12, 29, 12, 0, 0, DateTimeKind.Utc);

    private readonly Dictionary<string, User> _users = new();
    private readonly List<NotificationSubscription> _subscriptions = [];
    private readonly List<Notification> _rows = [];

    private string AddUser(string id, UserRole role, bool isActive = true, string? userName = "login")
    {
        _users[id] = new User { Id = id, Role = role, IsActive = isActive, UserName = userName };
        return id;
    }

    private void Subscribe(string userId, NotificationType type, bool enabled = true, DateTime? enabledAt = null) =>
        _subscriptions.Add(new NotificationSubscription
        {
            UserId = userId,
            Type = type,
            IsEnabled = enabled,
            EnabledAt = enabledAt ?? Now.AddDays(-30)
        });

    private static NotificationCase Case(NotificationType type = NotificationType.Downtime, string key = "k",
        string? adjusterId = null, bool toLead = false, bool toManagers = false, DateTime? occurredAt = null) =>
        new(type, key, null, Guid.NewGuid(), null, occurredAt ?? Now.AddMinutes(-10), "ТПА-1", adjusterId, toLead, toManagers);

    private static NotificationCase Offline(string key) =>
        Case(NotificationType.ConnectionLost, key, adjusterId: "adj");

    /// <summary>Проход с сохранением новых строк, как это делает обходчик.</summary>
    private NotificationPlan Pass(string? leadId, DateTime? now, params NotificationCase[] cases)
    {
        var plan = NotificationPlanner.Apply(cases, _rows,
            new NotificationAudience(_users, leadId, _subscriptions), now ?? Now);
        _rows.AddRange(plan.Create);
        return plan;
    }

    private NotificationPlan Pass(string? leadId, params NotificationCase[] cases) => Pass(leadId, null, cases);

    [Fact]
    public void Creates_row_with_case_fields()
    {
        AddUser("adj", UserRole.Adjuster);
        var c = Case(adjusterId: "adj") with { SourceId = Guid.NewGuid(), TaskId = Guid.NewGuid() };

        var row = Pass(null, c).Create.Should().ContainSingle().Subject;

        row.Should().BeEquivalentTo(new Notification
        {
            UserId = "adj",
            Type = c.Type,
            SourceKey = c.SourceKey,
            SourceId = c.SourceId,
            ImmId = c.ImmId,
            TaskId = c.TaskId,
            Text = c.Text,
            OccurredAt = c.OccurredAt,
            CreatedAt = Now
        });
    }

    [Fact]
    public void Second_pass_creates_nothing()
    {
        AddUser("adj", UserRole.Adjuster);
        AddUser("lead", UserRole.ShiftLead);
        var c = Case(adjusterId: "adj", toLead: true);
        Pass("lead", c).HasChanges.Should().BeTrue();

        var plan = Pass("lead", c);

        plan.Create.Should().BeEmpty();
        plan.HasChanges.Should().BeFalse();
    }

    [Fact]
    public void Read_row_is_not_repeated()
    {
        AddUser("adj", UserRole.Adjuster);
        var c = Case(adjusterId: "adj");
        Pass(null, c);
        _rows[0].ReadAt = Now;

        Pass(null, c).Create.Should().BeEmpty();
    }

    [Fact]
    public void Reassign_creates_only_for_new_adjuster()
    {
        AddUser("a", UserRole.Adjuster);
        AddUser("b", UserRole.Adjuster);
        Pass(null, Case(adjusterId: "a"));
        var old = _rows[0];

        var plan = Pass(null, Case(adjusterId: "b"));

        plan.Create.Should().ContainSingle().Which.UserId.Should().Be("b");
        _rows.Should().HaveCount(2).And.Contain(old);
        old.UserId.Should().Be("a");
        old.ReadAt.Should().BeNull();
    }

    [Theory]
    [InlineData(UserRole.Adjuster, false, "login")]
    [InlineData(UserRole.Adjuster, true, null)]
    [InlineData(UserRole.Adjuster, true, "")]
    [InlineData(UserRole.Observer, true, "login")]
    [InlineData(UserRole.Operator, true, "login")]
    [InlineData(UserRole.Emulator, true, "login")]
    public void Unusable_user_gets_nothing(UserRole role, bool isActive, string? userName)
    {
        AddUser("u", role, isActive, userName);
        Subscribe("u", NotificationType.Downtime);

        Pass("u", Case(adjusterId: "u", toLead: true, toManagers: true)).Create.Should().BeEmpty();
    }

    [Fact]
    public void Handover_unread_moves_to_new_lead()
    {
        AddUser("a", UserRole.ShiftLead);
        AddUser("b", UserRole.ShiftLead);
        var c = Case(toLead: true);
        Pass("a", c);

        var plan = Pass("b", c);

        plan.Create.Should().ContainSingle().Which.Should().Match<Notification>(n => n.UserId == "b" && n.IsLead);
        plan.HasChanges.Should().BeTrue();
        _rows.Should().HaveCount(2);
        _rows[0].IsLead.Should().BeFalse();
    }

    [Fact]
    public void Handover_read_by_lead_does_not_move()
    {
        AddUser("a", UserRole.ShiftLead);
        AddUser("b", UserRole.ShiftLead);
        var c = Case(toLead: true);
        Pass("a", c);
        _rows[0].ReadAt = Now;
        _rows[0].ReadAsLead = true;

        Pass("b", c).Create.Should().BeEmpty();
        Pass("a", c).Create.Should().BeEmpty();
        _rows.Should().ContainSingle();
    }

    [Fact]
    public void Read_mark_survives_deactivated_lead()
    {
        AddUser("a", UserRole.ShiftLead);
        AddUser("b", UserRole.ShiftLead);
        AddUser("c", UserRole.ShiftLead);
        var c = Case(toLead: true);
        Pass("a", c);
        _rows[0].ReadAt = Now;
        _rows[0].ReadAsLead = true;
        _users["a"].IsActive = false;

        Pass("b", c).Create.Should().BeEmpty();
        Pass("c", c).Create.Should().BeEmpty();
    }

    [Fact]
    public void Read_after_handover_is_not_a_lead_read()
    {
        AddUser("a", UserRole.ShiftLead);
        AddUser("b", UserRole.ShiftLead);
        AddUser("c", UserRole.ShiftLead);
        var c = Case(toLead: true);
        Pass("a", c);
        Pass("b", c);
        _rows[0].ReadAt = Now;

        Pass("c", c).Create.Should().ContainSingle().Which.UserId.Should().Be("c");
    }

    [Fact]
    public void Same_lead_after_break_gets_no_repeat()
    {
        AddUser("a", UserRole.ShiftLead);
        var c = Case(toLead: true);
        Pass("a", c);
        Pass(null, c);
        _rows[0].IsLead.Should().BeFalse();

        var plan = Pass("a", c);

        plan.Create.Should().BeEmpty();
        plan.HasChanges.Should().BeTrue();
        _rows[0].IsLead.Should().BeTrue();
    }

    [Fact]
    public void Manager_as_lead_gets_only_subscribed()
    {
        AddUser("m", UserRole.Manager);
        Subscribe("m", NotificationType.Downtime, enabled: false);
        Subscribe("m", NotificationType.UnplannedRun);

        Pass("m", Case(toLead: true, toManagers: true)).Create.Should().BeEmpty();
        Pass("m", Case(NotificationType.UnplannedRun, "u", toLead: true, toManagers: true))
            .Create.Should().ContainSingle().Which.IsLead.Should().BeTrue();
    }

    [Fact]
    public void Manager_lead_read_blocks_next_lead()
    {
        AddUser("m", UserRole.Manager);
        AddUser("b", UserRole.ShiftLead);
        Subscribe("m", NotificationType.Downtime);
        var c = Case(toLead: true, toManagers: true);
        Pass("m", c);
        _rows[0].ReadAt = Now;
        _rows[0].ReadAsLead = true;

        Pass("b", c).Create.Should().BeEmpty();
    }

    [Fact]
    public void Manager_row_loses_IsLead_after_shift()
    {
        AddUser("m", UserRole.Manager);
        Subscribe("m", NotificationType.Downtime);
        var c = Case(toLead: true, toManagers: true);
        Pass("m", c);

        var plan = Pass(null, c);

        plan.Create.Should().BeEmpty();
        plan.HasChanges.Should().BeTrue();
        _rows.Should().ContainSingle().Which.IsLead.Should().BeFalse();
    }

    [Fact]
    public void Disappeared_case_leaves_rows_untouched()
    {
        AddUser("a", UserRole.ShiftLead);
        Pass("a", Case(toLead: true));

        var plan = Pass(null);

        plan.HasChanges.Should().BeFalse();
        _rows.Should().ContainSingle().Which.IsLead.Should().BeTrue();
    }

    [Theory]
    [InlineData(-1, false)]
    [InlineData(0, true)]
    public void Subscription_ignores_cases_before_enabled(int secondsFromEnabled, bool expected)
    {
        AddUser("m", UserRole.Manager);
        var enabledAt = Now.AddHours(-1);
        Subscribe("m", NotificationType.Downtime, enabledAt: enabledAt);

        Pass(null, Case(toManagers: true, occurredAt: enabledAt.AddSeconds(secondsFromEnabled)))
            .Create.Should().HaveCount(expected ? 1 : 0);
    }

    [Fact]
    public void Disabled_subscription_creates_nothing()
    {
        AddUser("m", UserRole.Admin);
        Subscribe("m", NotificationType.Downtime, enabled: false);

        Pass(null, Case(toManagers: true)).Create.Should().BeEmpty();
    }

    [Fact]
    public void Offline_rows_within_minute_share_group()
    {
        AddUser("adj", UserRole.Adjuster);
        var first = new[] { Offline("1"), Offline("2"), Offline("3") };
        var group = Pass(null, first).Create.Select(n => n.GroupKey).Distinct().Should().ContainSingle().Subject;
        group.Should().NotBeNull();

        var fourth = Offline("4");
        Pass(null, Now.AddSeconds(50), [.. first, fourth]).Create.Single().GroupKey.Should().Be(group);

        Pass(null, Now.AddSeconds(61), [.. first, fourth, Offline("5")])
            .Create.Single().GroupKey.Should().NotBeNull().And.NotBe(group!.Value);
    }

    [Fact]
    public void Offline_group_older_than_minute_is_not_joined_after_its_first_case_gone()
    {
        AddUser("adj", UserRole.Adjuster);
        var group = Pass(null, Offline("1")).Create.Single().GroupKey;
        Pass(null, Now.AddSeconds(50), Offline("1"), Offline("2")).Create.Single().GroupKey.Should().Be(group);

        // Случай первой строки исчез; строка моложе 60 с осталась, но группа начата 61 с назад.
        Pass(null, Now.AddSeconds(61), Offline("2"), Offline("3"))
            .Create.Single().GroupKey.Should().NotBeNull().And.NotBe(group!.Value);
    }

    [Fact]
    public void Offline_groups_are_personal()
    {
        AddUser("adj", UserRole.Adjuster);
        AddUser("lead", UserRole.ShiftLead);

        var rows = Pass("lead", Offline("1") with { ToLead = true }, Offline("2") with { ToLead = true }).Create;

        rows.GroupBy(n => n.UserId).Should().HaveCount(2)
            .And.OnlyContain(g => g.Select(n => n.GroupKey).Distinct().Count() == 1);
        rows.Select(n => n.GroupKey).Distinct().Should().HaveCount(2);
    }

    [Fact]
    public void Only_connection_lost_is_grouped()
    {
        AddUser("adj", UserRole.Adjuster);

        Pass(null, Case(adjusterId: "adj")).Create.Single().GroupKey.Should().BeNull();
    }

    [Theory]
    [InlineData(UserRole.Manager, NotificationType.Downtime, false)]
    [InlineData(UserRole.Manager, NotificationType.ConnectionLost, false)]
    [InlineData(UserRole.Manager, NotificationType.SetupOutput, true)]
    [InlineData(UserRole.Manager, NotificationType.UnplannedRun, true)]
    [InlineData(UserRole.Admin, NotificationType.Downtime, false)]
    [InlineData(UserRole.Admin, NotificationType.ConnectionLost, true)]
    [InlineData(UserRole.Admin, NotificationType.SetupOutput, true)]
    [InlineData(UserRole.Admin, NotificationType.UnplannedRun, true)]
    public void Subscription_defaults_follow_spec(UserRole role, NotificationType type, bool expected)
    {
        SubscriptionDefaults.Types.Should().Contain(type);
        SubscriptionDefaults.IsEnabled(role, type).Should().Be(expected);
    }
}
