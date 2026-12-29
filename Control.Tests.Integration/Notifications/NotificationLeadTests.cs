using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Control.Core.Entities;
using Control.Core.Enums;
using Control.Tests.Integration.Infrastructure;
using Xunit;
using Task = System.Threading.Tasks.Task;
using TaskStatus = Control.Core.Enums.TaskStatus;

namespace Control.Tests.Integration.Notifications;

/// <summary>Старший текущей смены. Смена на все сутки, поэтому «сейчас» всегда попадает в неё.</summary>
[Collection("Integration")]
public class NotificationLeadTests : IClassFixture<IntegrationTestFactory>, IAsyncLifetime
{
    private readonly NotificationTestData _data;

    public NotificationLeadTests(IntegrationTestFactory factory) => _data = new NotificationTestData(factory);

    public async Task InitializeAsync()
    {
        await _data.ResetSettingsAsync();
        await _data.DbAsync(async db =>
        {
            await db.ShiftPlanDays.ExecuteDeleteAsync();
            await db.ShiftDefaultLeads.ExecuteDeleteAsync();
            await db.Shifts.ExecuteDeleteAsync();
            await db.Events.ExecuteDeleteAsync();
        });
        await _data.AddAsync(new Shift { StartMinutes = 0, DurationMinutes = 1440, TimeZoneId = "UTC" });
    }

    public Task DisposeAsync() => Task.CompletedTask;

    private async Task<Guid> DowntimeAsync()
    {
        var task = await _data.TaskAsync(TaskStatus.InProgress, adjusterId: null);
        return (await _data.DowntimeAsync(task, DateTime.UtcNow.AddMinutes(-20))).Id;
    }

    [Fact]
    public async Task DefaultLead_OfNotMaterializedDay_IsNotified()
    {
        var lead = await _data.UserAsync(UserRole.ShiftLead);
        await _data.AddAsync(new ShiftDefaultLead { Position = 1, ShiftLeadId = lead });
        var downtime = await DowntimeAsync();

        await _data.RunAsync();

        (await _data.RowsAsync(lead)).Should().ContainSingle(n => n.SourceId == downtime).Which.IsLead.Should().BeTrue();
        (await _data.DbAsync(db => db.ShiftPlanDays.AnyAsync())).Should().BeFalse();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Handover_MovesOnlyUnread(bool readByFirst)
    {
        var first = await _data.UserAsync(UserRole.ShiftLead);
        var second = await _data.UserAsync(UserRole.ShiftLead);
        var today = DateTime.UtcNow.Date;
        var item = new ShiftPlanItem
        {
            Position = 1, StartAtUtc = today, EndAtUtc = today.AddDays(1), TimeZoneId = "UTC", ShiftLeadId = first
        };
        await _data.AddAsync(new ShiftPlanDay { ShiftDate = DateOnly.FromDateTime(today), Items = [item] });
        var downtime = await DowntimeAsync();
        await _data.RunAsync();
        (await _data.RowsAsync(first)).Should().ContainSingle(n => n.SourceId == downtime);
        if (readByFirst)
        {
            await _data.DbAsync(db => db.Notifications.Where(n => n.UserId == first).ExecuteUpdateAsync(s => s
                .SetProperty(n => n.ReadAt, DateTime.UtcNow)
                .SetProperty(n => n.ReadAsLead, true)));
        }

        await _data.DbAsync(db => db.ShiftPlanItems.Where(i => i.Id == item.Id)
            .ExecuteUpdateAsync(s => s.SetProperty(i => i.ShiftLeadId, second)));
        await _data.RunAsync();

        (await _data.RowsAsync(second)).Should().HaveCount(readByFirst ? 0 : 1);
        (await _data.RowsAsync(first)).Should().ContainSingle().Which.IsLead.Should().BeFalse();
    }

    [Fact]
    public async Task ManagerFallback_GetsBySubscription()
    {
        // Раньше всех созданный активный Manager — резервный старший.
        var fallback = await _data.SubscribedAsync(createdAt: new DateTime(2000, 1, 1, 0, 0, 0, DateTimeKind.Utc));
        var downtime = await DowntimeAsync();

        await _data.RunAsync();

        (await _data.RowsAsync(fallback)).Should().ContainSingle(n => n.SourceId == downtime)
            .Which.IsLead.Should().BeTrue();
    }
}
