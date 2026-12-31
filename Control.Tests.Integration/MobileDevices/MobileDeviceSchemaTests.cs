using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Control.Core.Entities;
using Control.Infrastructure.Data;
using Control.Tests.Integration.Infrastructure;
using Xunit;
using Task = System.Threading.Tasks.Task;

namespace Control.Tests.Integration.MobileDevices;

/// <summary>BL-86: ограничения таблицы мобильных устройств.</summary>
[Collection("Integration")]
public class MobileDeviceSchemaTests : IClassFixture<IntegrationTestFactory>
{
    private readonly IntegrationTestFactory _factory;
    public MobileDeviceSchemaTests(IntegrationTestFactory factory) => _factory = factory;

    [Fact]
    public async Task Key_hash_is_unique()
    {
        var keyHash = NewKeyHash();
        await AddDeviceAsync(keyHash, _factory.TestAdjusterId);

        var act = () => AddDeviceAsync(keyHash, _factory.TestAdjusterId);

        (await act.Should().ThrowAsync<DbUpdateException>())
            .Which.InnerException.Should().BeOfType<PostgresException>()
            .Which.SqlState.Should().Be("23505");
    }

    [Theory]
    [InlineData(nameof(MobileDevice.RequestedById))]
    [InlineData(nameof(MobileDevice.StatusChangedById))]
    [InlineData(nameof(MobileDevice.LastUserId))]
    public async Task Referenced_user_cannot_be_deleted(string reference)
    {
        var userId = await AddUserAsync();
        await AddDeviceAsync(NewKeyHash(), _factory.TestAdjusterId, device =>
        {
            switch (reference)
            {
                case nameof(MobileDevice.RequestedById): device.RequestedById = userId; break;
                case nameof(MobileDevice.StatusChangedById): device.StatusChangedById = userId; break;
                default: device.LastUserId = userId; break;
            }
        });

        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ControlDbContext>();
        db.Users.Remove(await db.Users.SingleAsync(u => u.Id == userId));
        var act = () => db.SaveChangesAsync();

        (await act.Should().ThrowAsync<DbUpdateException>())
            .Which.InnerException.Should().BeOfType<PostgresException>()
            .Which.SqlState.Should().Be("23503");
    }

    private static string NewKeyHash() => Guid.NewGuid().ToString("N") + Guid.NewGuid().ToString("N");

    private async Task<string> AddUserAsync()
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ControlDbContext>();
        var user = new User { FullName = "Владелец устройства" };
        db.Users.Add(user);
        await db.SaveChangesAsync();
        return user.Id;
    }

    private async Task AddDeviceAsync(string keyHash, string userId, Action<MobileDevice>? configure = null)
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ControlDbContext>();
        var now = DateTime.UtcNow;
        var device = new MobileDevice
        {
            KeyHash = keyHash,
            RequestedById = userId,
            LastUserId = userId,
            CreatedAt = now,
            SignedInAt = now,
            LastSeenAt = now
        };
        configure?.Invoke(device);
        db.MobileDevices.Add(device);
        await db.SaveChangesAsync();
    }
}
