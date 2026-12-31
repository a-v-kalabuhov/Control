using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Control.Core.Enums;
using Control.Core.MobileDevices;
using Control.Infrastructure.Data;
using Control.Tests.Integration.Infrastructure;
using Xunit;
using Task = System.Threading.Tasks.Task;

namespace Control.Tests.Integration.MobileDevices;

/// <summary>BL-86: вход с мобильного устройства.</summary>
[Collection("Integration")]
public class MobileLoginTests : IClassFixture<IntegrationTestFactory>
{
    private readonly IntegrationTestFactory _factory;
    private readonly HttpClient _client;

    public MobileLoginTests(IntegrationTestFactory factory)
    {
        _factory = factory;
        _client = factory.CreateClient();
    }

    private static async Task<JsonElement> ReadAsync(HttpResponseMessage response, HttpStatusCode code = HttpStatusCode.OK)
    {
        response.StatusCode.Should().Be(code);
        return await response.Content.ReadFromJsonAsync<JsonElement>();
    }

    private static bool IsEmpty(JsonElement json, string name) =>
        !json.TryGetProperty(name, out var value) || value.ValueKind == JsonValueKind.Null;

    [Theory]
    [InlineData(UserRole.Adjuster)]
    [InlineData(UserRole.ShiftLead)]
    public async Task First_login_creates_pending_device(UserRole role)
    {
        var user = await _factory.CreateMobileUserAsync(role);
        var key = MobileDeviceTestApi.NewKey();

        var json = await ReadAsync(await _client.MobileLoginAsync(key, user));

        json.GetProperty("status").GetString().Should().Be("Pending");
        json.GetProperty("user").GetProperty("id").GetString().Should().Be(user.Id);
        IsEmpty(json, "accessToken").Should().BeTrue();
        IsEmpty(json, "expiresAt").Should().BeTrue();

        var device = (await _factory.FindDeviceAsync(key))!;
        device.RequestedById.Should().Be(user.Id);
        device.LastUserId.Should().Be(user.Id);
        device.SessionId.Should().NotBeNull();
        device.KeyHash.Should().Be(MobileDeviceKey.Hash(key));
        device.Name.Should().Be("Планшет 1");
        device.Model.Should().Be("Samsung Galaxy Tab A8");
        device.OsVersion.Should().Be("14");
        device.AppVersion.Should().Be("1.0.0");
        device.Note.Should().BeEmpty();
    }

    [Fact]
    public async Task Wrong_password_is_unauthorized()
    {
        var user = await _factory.CreateMobileUserAsync();
        var key = MobileDeviceTestApi.NewKey();

        var json = await ReadAsync(await _client.MobileLoginAsync(key, user, password: "Wrong1!x"),
            HttpStatusCode.Unauthorized);

        json.GetProperty("message").GetString().Should().Be("Неверный логин или пароль");
        (await _factory.FindDeviceAsync(key)).Should().BeNull();
    }

    [Fact]
    public async Task Inactive_user_is_unauthorized()
    {
        var user = await _factory.CreateMobileUserAsync();
        await UpdateDbAsync(db => db.Users.Where(u => u.Id == user.Id)
            .ExecuteUpdateAsync(s => s.SetProperty(u => u.IsActive, false)));
        var key = MobileDeviceTestApi.NewKey();

        var json = await ReadAsync(await _client.MobileLoginAsync(key, user), HttpStatusCode.Unauthorized);

        json.GetProperty("message").GetString().Should().Be("Учётная запись деактивирована");
        (await _factory.FindDeviceAsync(key)).Should().BeNull();
    }

    [Theory]
    [InlineData(UserRole.Manager)]
    [InlineData(UserRole.Admin)]
    [InlineData(UserRole.Observer)]
    [InlineData(UserRole.Operator)]
    [InlineData(UserRole.Emulator)]
    public async Task Other_roles_are_forbidden(UserRole role)
    {
        var user = await _factory.CreateMobileUserAsync(role);
        var key = MobileDeviceTestApi.NewKey();

        var json = await ReadAsync(await _client.MobileLoginAsync(key, user), HttpStatusCode.Forbidden);

        json.GetProperty("message").GetString().Should()
            .Be("Приложение доступно только наладчикам и старшим смены");
        (await _factory.FindDeviceAsync(key)).Should().BeNull();
    }

    [Theory]
    [InlineData(null, HttpStatusCode.BadRequest)]
    [InlineData(42, HttpStatusCode.BadRequest)]
    [InlineData(129, HttpStatusCode.BadRequest)]
    [InlineData(43, HttpStatusCode.OK)]
    [InlineData(128, HttpStatusCode.OK)]
    public async Task Device_key_length_is_validated(int? length, HttpStatusCode expected)
    {
        var user = await _factory.CreateMobileUserAsync();
        // случайное начало — ключи разных прогонов теста не совпадают
        var key = length is null
            ? null
            : (Guid.NewGuid().ToString("N") + new string('k', 128))[..Math.Min(length.Value, 128)]
              + new string('k', Math.Max(0, length.Value - 128));

        var response = await _client.PostAsJsonAsync("/api/mobile/login",
            new { deviceKey = key, login = user.Login, password = user.Password });

        response.StatusCode.Should().Be(expected);
    }

    [Fact]
    public async Task Repeated_login_keeps_the_device()
    {
        var user = await _factory.CreateMobileUserAsync();
        var key = MobileDeviceTestApi.NewKey();
        await ReadAsync(await _client.MobileLoginAsync(key, user));
        var first = (await _factory.FindDeviceAsync(key))!;

        await ReadAsync(await _client.MobileLoginAsync(key, user));

        // FindDeviceAsync требует ровно одну строку
        var second = (await _factory.FindDeviceAsync(key))!;
        second.Id.Should().Be(first.Id);
        second.RequestedById.Should().Be(first.RequestedById);
        second.CreatedAt.Should().Be(first.CreatedAt);
    }

    [Fact]
    public async Task Second_user_on_approved_device_gets_token_at_once()
    {
        var first = await _factory.CreateMobileUserAsync();
        var second = await _factory.CreateMobileUserAsync(UserRole.ShiftLead);
        var key = MobileDeviceTestApi.NewKey();
        await ReadAsync(await _client.MobileLoginAsync(key, first));
        await _factory.SetDeviceStatusAsync(key, MobileDeviceStatus.Approved);

        var json = await ReadAsync(await _client.MobileLoginAsync(key, second));

        json.GetProperty("status").GetString().Should().Be("Approved");
        json.GetProperty("accessToken").GetString().Should().NotBeNullOrEmpty();
        IsEmpty(json, "expiresAt").Should().BeFalse();
        json.GetProperty("user").GetProperty("id").GetString().Should().Be(second.Id);
        var device = (await _factory.FindDeviceAsync(key))!;
        device.LastUserId.Should().Be(second.Id);
        device.RequestedById.Should().Be(first.Id);
    }

    [Fact]
    public async Task New_login_updates_versions_only()
    {
        var user = await _factory.CreateMobileUserAsync();
        var key = MobileDeviceTestApi.NewKey();
        await ReadAsync(await _client.MobileLoginAsync(key, user));
        await UpdateDbAsync(db => db.MobileDevices.Where(d => d.KeyHash == MobileDeviceKey.Hash(key))
            .ExecuteUpdateAsync(s => s.SetProperty(d => d.Note, "примечание")));

        await ReadAsync(await _client.MobileLoginAsync(key, user,
            name: "Другое имя", model: "Другая модель", osVersion: "15", appVersion: "1.2.0"));

        var device = (await _factory.FindDeviceAsync(key))!;
        device.OsVersion.Should().Be("15");
        device.AppVersion.Should().Be("1.2.0");
        device.Name.Should().Be("Планшет 1");
        device.Model.Should().Be("Samsung Galaxy Tab A8");
        device.Note.Should().Be("примечание");
    }

    [Fact]
    public async Task Blocked_device_gets_blocked_and_is_not_changed()
    {
        var user = await _factory.CreateMobileUserAsync();
        var other = await _factory.CreateMobileUserAsync();
        var key = MobileDeviceTestApi.NewKey();
        await ReadAsync(await _client.MobileLoginAsync(key, user));
        await _factory.SetDeviceStatusAsync(key, MobileDeviceStatus.Blocked);
        var before = (await _factory.FindDeviceAsync(key))!;

        var json = await ReadAsync(await _client.MobileLoginAsync(key, other, appVersion: "9.9.9"));

        json.GetProperty("status").GetString().Should().Be("Blocked");
        IsEmpty(json, "accessToken").Should().BeTrue();
        IsEmpty(json, "expiresAt").Should().BeTrue();
        IsEmpty(json, "user").Should().BeTrue();
        var after = (await _factory.FindDeviceAsync(key))!;
        after.SessionId.Should().BeNull();
        after.LastUserId.Should().Be(before.LastUserId);
        after.AppVersion.Should().Be(before.AppVersion);
        after.LastSeenAt.Should().Be(before.LastSeenAt);
    }

    [Fact]
    public async Task Blocked_device_with_wrong_password_is_unauthorized()
    {
        var user = await _factory.CreateMobileUserAsync();
        var key = MobileDeviceTestApi.NewKey();
        await ReadAsync(await _client.MobileLoginAsync(key, user));
        await _factory.SetDeviceStatusAsync(key, MobileDeviceStatus.Blocked);

        var response = await _client.MobileLoginAsync(key, user, password: "Wrong1!x");

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task Long_name_is_cut_without_breaking_surrogate_pair()
    {
        var user = await _factory.CreateMobileUserAsync();
        var key = MobileDeviceTestApi.NewKey();

        await ReadAsync(await _client.MobileLoginAsync(key, user, name: new string('а', 99) + "😀" + "\0"));

        (await _factory.FindDeviceAsync(key))!.Name.Should().Be(new string('а', 99));
    }

    [Fact]
    public async Task Missing_name_is_stored_empty()
    {
        var user = await _factory.CreateMobileUserAsync();
        var key = MobileDeviceTestApi.NewKey();

        await ReadAsync(await _client.MobileLoginAsync(key, user, name: null));

        (await _factory.FindDeviceAsync(key))!.Name.Should().BeEmpty();
    }

    [Fact]
    public async Task Parallel_first_logins_create_one_device()
    {
        var user = await _factory.CreateMobileUserAsync();
        var key = MobileDeviceTestApi.NewKey();

        var responses = await Task.WhenAll(
            Enumerable.Range(0, 5).Select(_ => _client.MobileLoginAsync(key, user)));

        responses.Should().OnlyContain(r => r.StatusCode == HttpStatusCode.OK);
        (await _factory.FindDeviceAsync(key)).Should().NotBeNull();
    }

    [Fact]
    public async Task Block_committed_during_login_leaves_no_session()
    {
        var user = await _factory.CreateMobileUserAsync();
        var key = MobileDeviceTestApi.NewKey();
        await ReadAsync(await _client.MobileLoginAsync(key, user));
        var hash = MobileDeviceKey.Hash(key);

        var response = await LoginWhileLockedAsync(key, user, db => db.MobileDevices
            .Where(d => d.KeyHash == hash)
            .ExecuteUpdateAsync(s => s
                .SetProperty(d => d.Status, MobileDeviceStatus.Blocked)
                .SetProperty(d => d.SessionId, (Guid?)null)));

        var json = await ReadAsync(response);
        json.GetProperty("status").GetString().Should().Be("Blocked");
        (await _factory.FindDeviceAsync(key))!.SessionId.Should().BeNull();
    }

    [Fact]
    public async Task Password_change_committed_during_login_rejects_it()
    {
        var user = await _factory.CreateMobileUserAsync();
        var key = MobileDeviceTestApi.NewKey();
        await ReadAsync(await _client.MobileLoginAsync(key, user));
        var sessionId = (await _factory.FindDeviceAsync(key))!.SessionId;

        var response = await LoginWhileLockedAsync(key, user, db => db.Users
            .Where(u => u.Id == user.Id)
            .ExecuteUpdateAsync(s => s.SetProperty(u => u.SecurityStamp, Guid.NewGuid().ToString())));

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        (await _factory.FindDeviceAsync(key))!.SessionId.Should().Be(sessionId);
    }

    /// <summary>Держит строку изменённой в своей транзакции, пока вход не встанет на блокировку, и фиксирует.</summary>
    private async Task<HttpResponseMessage> LoginWhileLockedAsync(
        string key, MobileUser user, Func<ControlDbContext, Task<int>> update)
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ControlDbContext>();
        await using var transaction = await db.Database.BeginTransactionAsync();
        (await update(db)).Should().Be(1);

        var login = _client.MobileLoginAsync(key, user);
        await WaitForLockWaiterAsync();
        await transaction.CommitAsync();
        return await login;
    }

    private async Task WaitForLockWaiterAsync()
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ControlDbContext>();
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (DateTime.UtcNow < deadline)
        {
            var waiting = await db.Database.SqlQueryRaw<int>(
                "SELECT count(*)::int AS \"Value\" FROM pg_stat_activity " +
                "WHERE datname = current_database() AND wait_event_type = 'Lock'").SingleAsync();
            if (waiting > 0)
                return;
            await Task.Delay(50);
        }
        throw new TimeoutException("Вход не дошёл до ожидания блокировки");
    }

    private async Task UpdateDbAsync(Func<ControlDbContext, Task<int>> update)
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ControlDbContext>();
        (await update(db)).Should().Be(1);
    }
}
