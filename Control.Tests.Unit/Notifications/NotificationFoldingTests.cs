using FluentAssertions;
using Control.Core.DTOs.Notifications;
using Control.Core.Entities;
using Control.Core.Enums;
using Control.Core.Notifications;
using Xunit;

namespace Control.Tests.Unit.Notifications;

public class NotificationFoldingTests
{
    private static readonly DateTime Now = new(2026, 12, 29, 10, 0, 0, DateTimeKind.Utc);

    private static Notification Row(long id, Guid? group = null, bool read = false) => new()
    {
        Id = id,
        Type = group is null ? NotificationType.Downtime : NotificationType.ConnectionLost,
        Text = $"Строка {id}",
        ImmId = Guid.NewGuid(),
        GroupKey = group,
        OccurredAt = Now.AddMinutes(-id),
        CreatedAt = Now.AddSeconds(id),
        ReadAt = read ? Now : null
    };

    [Fact]
    public void Two_rows_of_group_stay_separate()
    {
        var group = Guid.NewGuid();

        var items = NotificationFolding.Fold([Row(1, group), Row(2, group)]);

        items.Select(i => i.Id).Should().Equal(2, 1);
        items.Should().OnlyContain(i => i.Rows == null);
        items[0].Text.Should().Be("Строка 2");
    }

    [Fact]
    public void Three_rows_of_group_fold_into_one_item()
    {
        var group = Guid.NewGuid();
        var first = Row(1, group);

        var items = NotificationFolding.Fold([Row(3, group), first, Row(2, group), Row(4)]);

        items.Select(i => i.Id).Should().Equal(4, 1);
        var summary = items[1];
        summary.Text.Should().Be("Нет связи с 3 ТПА");
        summary.Type.Should().Be(NotificationType.ConnectionLost);
        summary.ImmId.Should().Be(first.ImmId);
        summary.CreatedAt.Should().Be(first.CreatedAt);
        summary.OccurredAt.Should().Be(Now.AddMinutes(-3));
        summary.Rows!.Select(r => r.Id).Should().Equal(1, 2, 3);
    }

    [Fact]
    public void Summary_with_any_new_row_is_new_and_lists_only_unread_ids()
    {
        var group = Guid.NewGuid();

        var item = NotificationFolding.Fold([Row(1, group), Row(2, group, read: true), Row(3, group, read: true)])
            .Single();

        item.Status.Should().Be(NotificationStatus.New);
        item.UnreadIds.Should().Equal(1);
        item.Rows!.Select(r => r.Status).Should()
            .Equal(NotificationStatus.New, NotificationStatus.Read, NotificationStatus.Read);
    }

    [Fact]
    public void Summary_of_read_rows_is_read()
    {
        var group = Guid.NewGuid();

        var item = NotificationFolding.Fold(
            [Row(1, group, read: true), Row(2, group, read: true), Row(3, group, read: true)]).Single();

        item.Status.Should().Be(NotificationStatus.Read);
        item.UnreadIds.Should().BeEmpty();
    }
}
