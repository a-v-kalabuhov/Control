using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Control.Core.DTOs.Notifications;
using Control.Core.Entities;
using Control.Core.Enums;
using Control.Tests.Integration.Infrastructure;
using Xunit;
using Task = System.Threading.Tasks.Task;

namespace Control.Tests.Integration.Notifications;

/// <summary>MUN-09: список, опрос, прочтение и подписки.</summary>
[Collection("Integration")]
public class NotificationsApiTests : IClassFixture<IntegrationTestFactory>
{
    private static readonly JsonSerializerOptions Json =
        new(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter() } };

    private static readonly DateTime Base = new(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc);

    private readonly IntegrationTestFactory _factory;
    private readonly NotificationTestData _data;

    public NotificationsApiTests(IntegrationTestFactory factory)
    {
        _factory = factory;
        _data = new NotificationTestData(factory);
    }

    private async Task<Notification> RowAsync(string userId, NotificationType type = NotificationType.Downtime,
        Guid? group = null, DateTime? createdAt = null, bool isLead = false, DateTime? occurredAt = null)
    {
        var row = new Notification
        {
            UserId = userId,
            Type = type,
            SourceKey = $"test:{Guid.NewGuid():N}",
            ImmId = _factory.TestImmId,
            Text = "Уведомление",
            GroupKey = group,
            OccurredAt = occurredAt ?? createdAt ?? Base,
            CreatedAt = createdAt ?? Base,
            IsLead = isLead
        };
        await _data.AddAsync(row);
        return row;
    }

    private static async Task<NotificationPageDto> ListAsync(HttpClient client, string query = "") =>
        (await client.GetFromJsonAsync<NotificationPageDto>($"/api/notifications{query}", Json))!;

    private static async Task<NotificationPollDto> PollAsync(HttpClient client, long? afterId = null) =>
        (await client.GetFromJsonAsync<NotificationPollDto>(
            $"/api/notifications/poll{(afterId is null ? "" : $"?afterId={afterId}")}", Json))!;

    private static async Task<HttpStatusCode> ReadAsync(HttpClient client, long id) =>
        (await client.PostAsync($"/api/notifications/{id}/read", null)).StatusCode;

    [Fact]
    public async Task List_returns_own_rows_newest_first()
    {
        var (userId, client) = await _factory.SignInAsync(UserRole.Adjuster);
        var (otherId, _) = await _factory.SignInAsync(UserRole.Adjuster);
        var first = await RowAsync(userId);
        await RowAsync(otherId);
        var second = await RowAsync(userId);

        var page = await ListAsync(client);

        page.Items.Select(i => i.Id).Should().Equal(second.Id, first.Id);
        page.NextCursor.Should().BeNull();
    }

    [Fact]
    public async Task List_filters_by_type_status_and_period()
    {
        var (userId, client) = await _factory.SignInAsync(UserRole.Adjuster);
        var downtime = await RowAsync(userId, createdAt: Base);
        var issued = await RowAsync(userId, NotificationType.TaskIssued, createdAt: Base.AddDays(1));
        var later = await RowAsync(userId, createdAt: Base.AddDays(2));
        await ReadAsync(client, downtime.Id);

        (await ListAsync(client, "?type=TaskIssued")).Items.Select(i => i.Id).Should().Equal(issued.Id);
        (await ListAsync(client, "?status=Read")).Items.Select(i => i.Id).Should().Equal(downtime.Id);
        (await ListAsync(client, "?status=New")).Items.Select(i => i.Id).Should().Equal(later.Id, issued.Id);
        (await ListAsync(client, "?from=2026-12-02T00:00:00Z&to=2026-12-03T00:00:00Z"))
            .Items.Select(i => i.Id).Should().Equal(issued.Id);
    }

    [Fact]
    public async Task List_pages_have_no_repeats_or_gaps()
    {
        var (userId, client) = await _factory.SignInAsync(UserRole.Adjuster);
        var ids = new List<long>();
        for (var i = 0; i < 5; i++)
            ids.Add((await RowAsync(userId)).Id);
        ids.Reverse();

        var seen = new List<long>();
        var pages = 0;
        long? cursor = null;
        do
        {
            var page = await ListAsync(client, $"?limit=2{(cursor is null ? "" : $"&cursor={cursor}")}");
            seen.AddRange(page.Items.Select(i => i.Id));
            cursor = page.NextCursor;
            pages++;
        } while (cursor is not null && pages < 10);

        pages.Should().Be(3);
        seen.Should().Equal(ids);
    }

    [Fact]
    public async Task Cursor_survives_row_leaving_the_filter()
    {
        var (userId, client) = await _factory.SignInAsync(UserRole.Adjuster);
        var ids = new List<long>();
        for (var i = 0; i < 4; i++)
            ids.Add((await RowAsync(userId)).Id);
        ids.Reverse();

        var first = await ListAsync(client, "?status=New&limit=2");
        await ReadAsync(client, first.NextCursor!.Value);
        var second = await ListAsync(client, $"?status=New&limit=2&cursor={first.NextCursor}");

        first.Items.Select(i => i.Id).Should().Equal(ids[0], ids[1]);
        second.Items.Select(i => i.Id).Should().Equal(ids[2], ids[3]);
        second.NextCursor.Should().BeNull();
    }

    [Fact]
    public async Task Cursor_row_that_joined_summary_does_not_hide_older_items()
    {
        var (userId, client) = await _factory.SignInAsync(UserRole.Adjuster);
        var group = Guid.NewGuid();
        var oldest = await RowAsync(userId, NotificationType.ConnectionLost, group);
        var downtime = await RowAsync(userId);
        var cursorRow = await RowAsync(userId, NotificationType.ConnectionLost, group);

        var first = await ListAsync(client, "?limit=1");
        // Третья строка группы: прежняя строка курсора теперь внутри сводной с Id первой строки.
        await RowAsync(userId, NotificationType.ConnectionLost, group);
        var second = await ListAsync(client, $"?cursor={first.NextCursor}");

        first.NextCursor.Should().Be(cursorRow.Id);
        second.Items.Select(i => i.Id).Should().Equal(downtime.Id, oldest.Id);
        second.Items[1].Rows.Should().HaveCount(3);
    }

    [Fact]
    public async Task List_period_is_compared_with_case_time()
    {
        var (userId, client) = await _factory.SignInAsync(UserRole.Adjuster);
        var row = await RowAsync(userId, createdAt: Base, occurredAt: Base.AddDays(-3));

        (await ListAsync(client, "?from=2026-12-01T00:00:00Z")).Items.Should().BeEmpty();
        (await ListAsync(client, "?from=2026-11-28T00:00:00Z&to=2026-11-29T00:00:00Z"))
            .Items.Select(i => i.Id).Should().Equal(row.Id);
    }

    [Fact]
    public async Task Poll_returns_unread_rows_after_id()
    {
        var (userId, client) = await _factory.SignInAsync(UserRole.Adjuster);
        (await PollAsync(client)).LastId.Should().Be(0);
        var old = await RowAsync(userId);

        var initial = await PollAsync(client);
        initial.Items.Should().BeEmpty();
        initial.LastId.Should().Be(old.Id);
        initial.UnreadCount.Should().Be(1);

        var fresh = await RowAsync(userId);
        var next = await PollAsync(client, initial.LastId);
        next.Items.Select(i => i.Id).Should().Equal(fresh.Id);
        next.LastId.Should().Be(fresh.Id);
        next.UnreadCount.Should().Be(2);

        await ReadAsync(client, fresh.Id);
        var last = await PollAsync(client, initial.LastId);
        last.Items.Should().BeEmpty();
        last.UnreadCount.Should().Be(1);
    }

    [Fact]
    public async Task Reading_one_row_of_summary_reads_the_group()
    {
        var (userId, client) = await _factory.SignInAsync(UserRole.Adjuster);
        var group = Guid.NewGuid();
        var rows = new List<Notification>();
        for (var i = 0; i < 3; i++)
            rows.Add(await RowAsync(userId, NotificationType.ConnectionLost, group));
        await RowAsync(userId);
        (await PollAsync(client)).UnreadCount.Should().Be(2);
        (await PollAsync(client, rows[1].Id)).Items.Should().Contain(i => i.Id == rows[0].Id && i.Rows!.Count == 3);

        (await ReadAsync(client, rows[1].Id)).Should().Be(HttpStatusCode.NoContent);

        (await PollAsync(client)).UnreadCount.Should().Be(1);
        (await _data.RowsAsync(userId)).Where(n => n.GroupKey == group).Should().OnlyContain(n => n.ReadAt != null);
    }

    [Fact]
    public async Task Reading_foreign_row_is_not_found_and_repeat_keeps_read_time()
    {
        var (userId, client) = await _factory.SignInAsync(UserRole.Adjuster);
        var (_, stranger) = await _factory.SignInAsync(UserRole.Adjuster);
        var row = await RowAsync(userId);

        (await ReadAsync(stranger, row.Id)).Should().Be(HttpStatusCode.NotFound);
        (await _data.RowsAsync(userId)).Single().ReadAt.Should().BeNull();

        (await ReadAsync(client, row.Id)).Should().Be(HttpStatusCode.NoContent);
        var readAt = (await _data.RowsAsync(userId)).Single().ReadAt;
        (await ReadAsync(client, row.Id)).Should().Be(HttpStatusCode.NoContent);

        readAt.Should().NotBeNull();
        (await _data.RowsAsync(userId)).Single().ReadAt.Should().Be(readAt);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Reading_remembers_whether_reader_was_lead(bool isLead)
    {
        var (userId, client) = await _factory.SignInAsync(UserRole.ShiftLead);
        var row = await RowAsync(userId, isLead: isLead);

        await ReadAsync(client, row.Id);

        (await _data.RowsAsync(userId)).Single().ReadAsLead.Should().Be(isLead);
    }

    [Fact]
    public async Task Subscriptions_default_by_role_and_keep_enabled_time()
    {
        var (userId, client) = await _factory.SignInAsync(UserRole.Manager);
        async Task<List<NotificationSubscriptionDto>> GetAsync() =>
            (await client.GetFromJsonAsync<List<NotificationSubscriptionDto>>(
                "/api/notifications/subscriptions", Json))!;
        async Task<HttpStatusCode> PutAsync(string type, bool isEnabled) =>
            (await client.PutAsJsonAsync($"/api/notifications/subscriptions/{type}", new { isEnabled })).StatusCode;
        Task<NotificationSubscription> SavedAsync() => _data.DbAsync(db => db.NotificationSubscriptions.AsNoTracking()
            .SingleAsync(s => s.UserId == userId && s.Type == NotificationType.Downtime));

        (await GetAsync()).Should().Equal(
            new NotificationSubscriptionDto(NotificationType.Downtime, false),
            new NotificationSubscriptionDto(NotificationType.ConnectionLost, false),
            new NotificationSubscriptionDto(NotificationType.SetupOutput, true),
            new NotificationSubscriptionDto(NotificationType.UnplannedRun, true));

        await _data.AddAsync(new NotificationSubscription
        {
            UserId = userId, Type = NotificationType.Downtime, IsEnabled = false, EnabledAt = Base
        });
        (await PutAsync("Downtime", true)).Should().Be(HttpStatusCode.NoContent);
        var enabledAt = (await SavedAsync()).EnabledAt;
        enabledAt.Should().BeAfter(Base);

        (await PutAsync("Downtime", true)).Should().Be(HttpStatusCode.NoContent);
        (await SavedAsync()).EnabledAt.Should().Be(enabledAt);
        (await GetAsync())[0].IsEnabled.Should().BeTrue();

        (await PutAsync("Downtime", false)).Should().Be(HttpStatusCode.NoContent);
        var disabled = await SavedAsync();
        disabled.IsEnabled.Should().BeFalse();
        disabled.EnabledAt.Should().Be(enabledAt);

        // Без isEnabled подписка не должна молча выключаться.
        (await PutAsync("Downtime", true)).Should().Be(HttpStatusCode.NoContent);
        (await client.PutAsJsonAsync("/api/notifications/subscriptions/Downtime", new { })).StatusCode
            .Should().Be(HttpStatusCode.BadRequest);
        (await SavedAsync()).IsEnabled.Should().BeTrue();

        (await PutAsync("TaskIssued", true)).Should().Be(HttpStatusCode.BadRequest);
        (await PutAsync("99", true)).Should().Be(HttpStatusCode.BadRequest);
    }
}
