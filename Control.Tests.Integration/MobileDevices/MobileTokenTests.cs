using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Control.Core.Enums;
using Control.Core.MobileDevices;
using Control.Infrastructure.Data;
using Control.Shared.Settings;
using Control.Tests.Integration.Infrastructure;
using Xunit;
using Task = System.Threading.Tasks.Task;

namespace Control.Tests.Integration.MobileDevices;

/// <summary>BL-86: выдача токена мобильному устройству и выход.</summary>
[Collection("Integration")]
public class MobileTokenTests : IClassFixture<IntegrationTestFactory>
{
    private readonly IntegrationTestFactory _factory;
    private readonly HttpClient _client;

    public MobileTokenTests(IntegrationTestFactory factory)
    {
        _factory = factory;
        _client = factory.CreateClient();
    }

    private static async Task<JsonElement> ReadAsync(HttpResponseMessage response)
    {
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        return await response.Content.ReadFromJsonAsync<JsonElement>();
    }

    private static bool IsEmpty(JsonElement json, string name) =>
        !json.TryGetProperty(name, out var value) || value.ValueKind == JsonValueKind.Null;

    private async Task<(MobileUser User, string Key)> LoggedInAsync(MobileDeviceStatus status = MobileDeviceStatus.Pending)
    {
        var user = await _factory.CreateMobileUserAsync();
        var key = MobileDeviceTestApi.NewKey();
        await ReadAsync(await _client.MobileLoginAsync(key, user));
        if (status != MobileDeviceStatus.Pending)
            await _factory.SetDeviceStatusAsync(key, status);
        return (user, key);
    }

    [Theory]
    [InlineData("""{"deviceKey":"unknown-key-unknown-key-unknown-key-unknown-key"}""")]
    [InlineData("""{"deviceKey":""}""")]
    [InlineData("{}")]
    public async Task Unknown_or_missing_key_is_unauthorized(string body)
    {
        var response = await _client.PostAsync("/api/mobile/token",
            new StringContent(body, System.Text.Encoding.UTF8, "application/json"));

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        (await response.Content.ReadFromJsonAsync<JsonElement>())
            .GetProperty("message").GetString().Should().NotBeNullOrEmpty();
    }

    [Fact]
    public async Task Pending_device_gets_token_after_approval_without_new_login()
    {
        var (user, key) = await LoggedInAsync();

        var pending = await ReadAsync(await _client.MobileTokenAsync(key));

        pending.GetProperty("status").GetString().Should().Be("Pending");
        pending.GetProperty("user").GetProperty("id").GetString().Should().Be(user.Id);
        IsEmpty(pending, "accessToken").Should().BeTrue();

        await _factory.SetDeviceStatusAsync(key, MobileDeviceStatus.Approved);
        var approved = await ReadAsync(await _client.MobileTokenAsync(key));

        approved.GetProperty("status").GetString().Should().Be("Approved");
        var jwt = new JwtSecurityTokenHandler().ReadJwtToken(approved.GetProperty("accessToken").GetString());
        var device = (await _factory.FindDeviceAsync(key))!;
        jwt.Claims.Single(c => c.Type == "device_id").Value.Should().Be(device.Id.ToString());
        jwt.Claims.Single(c => c.Type == "device_session").Value.Should().Be(device.SessionId.ToString());

        var minutes = _factory.Services.GetRequiredService<IOptions<JwtSettings>>().Value.ExpirationMinutes;
        approved.GetProperty("expiresAt").GetDateTime().ToUniversalTime().Should()
            .BeCloseTo(DateTime.UtcNow.AddMinutes(minutes), TimeSpan.FromMinutes(1));
    }

    [Fact]
    public async Task Blocked_device_gets_status_only()
    {
        var (_, key) = await LoggedInAsync(MobileDeviceStatus.Blocked);

        var json = await ReadAsync(await _client.MobileTokenAsync(key));

        json.GetProperty("status").GetString().Should().Be("Blocked");
        IsEmpty(json, "user").Should().BeTrue();
        IsEmpty(json, "accessToken").Should().BeTrue();
    }

    [Fact]
    public async Task Logout_ends_the_session_and_keeps_the_device()
    {
        var (user, key) = await LoggedInAsync(MobileDeviceStatus.Approved);

        var logout = await _client.MobileLogoutAsync(key);

        logout.StatusCode.Should().Be(HttpStatusCode.NoContent);
        var device = (await _factory.FindDeviceAsync(key))!;
        device.SessionId.Should().BeNull();
        device.LastUserId.Should().Be(user.Id);
        device.Status.Should().Be(MobileDeviceStatus.Approved);
        (await _client.MobileTokenAsync(key)).StatusCode.Should().Be(HttpStatusCode.Unauthorized);

        var again = await ReadAsync(await _client.MobileLoginAsync(key, user));
        again.GetProperty("status").GetString().Should().Be("Approved");
    }

    [Fact]
    public async Task Logout_is_always_no_content()
    {
        (await _client.MobileLogoutAsync(MobileDeviceTestApi.NewKey())).StatusCode
            .Should().Be(HttpStatusCode.NoContent);
        (await _client.PostAsync("/api/mobile/logout", null)).StatusCode
            .Should().Be(HttpStatusCode.NoContent);
    }

    [Theory]
    [InlineData("inactive")]
    [InlineData("no-login")]
    [InlineData("role")]
    public async Task Unfit_user_loses_the_session(string reason)
    {
        var (user, key) = await LoggedInAsync(MobileDeviceStatus.Approved);
        using (var scope = _factory.Services.CreateScope())
        {
            var users = scope.ServiceProvider.GetRequiredService<ControlDbContext>()
                .Users.Where(u => u.Id == user.Id);
            var rows = reason switch
            {
                "inactive" => await users.ExecuteUpdateAsync(s => s.SetProperty(u => u.IsActive, false)),
                "no-login" => await users.ExecuteUpdateAsync(s => s.SetProperty(u => u.UserName, (string?)null)),
                _ => await users.ExecuteUpdateAsync(s => s.SetProperty(u => u.Role, UserRole.Manager))
            };
            rows.Should().Be(1);
        }

        var response = await _client.MobileTokenAsync(key);

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        (await _factory.FindDeviceAsync(key))!.SessionId.Should().BeNull();
    }

    [Fact]
    public async Task App_version_is_updated_only_when_sent()
    {
        var (_, key) = await LoggedInAsync();

        await ReadAsync(await _client.MobileTokenAsync(key, "1.1.0"));
        (await _factory.FindDeviceAsync(key))!.AppVersion.Should().Be("1.1.0");

        await ReadAsync(await _client.MobileTokenAsync(key, null));
        (await _factory.FindDeviceAsync(key))!.AppVersion.Should().Be("1.1.0");
    }

    [Theory]
    [InlineData(MobileDeviceStatus.Pending)]
    [InlineData(MobileDeviceStatus.Approved)]
    public async Task Stale_last_seen_is_refreshed(MobileDeviceStatus status)
    {
        var (_, key) = await LoggedInAsync(status);
        await SetLastSeenAsync(key, DateTime.UtcNow.AddMinutes(-5));

        await ReadAsync(await _client.MobileTokenAsync(key));

        (await _factory.FindDeviceAsync(key))!.LastSeenAt.Should()
            .BeCloseTo(DateTime.UtcNow, TimeSpan.FromMinutes(1));
    }

    [Fact]
    public async Task Recent_last_seen_is_not_rewritten()
    {
        var (_, key) = await LoggedInAsync();
        await SetLastSeenAsync(key, DateTime.UtcNow.AddSeconds(-10));
        var before = (await _factory.FindDeviceAsync(key))!.LastSeenAt;

        await ReadAsync(await _client.MobileTokenAsync(key));

        (await _factory.FindDeviceAsync(key))!.LastSeenAt.Should().Be(before);
    }

    [Fact]
    public async Task Session_survives_server_restart()
    {
        var (_, key) = await LoggedInAsync(MobileDeviceStatus.Approved);

        using var restarted = _factory.WithWebHostBuilder(_ => { });
        var json = await ReadAsync(await restarted.CreateClient().MobileTokenAsync(key));

        json.GetProperty("status").GetString().Should().Be("Approved");
    }

    private async Task SetLastSeenAsync(string key, DateTime value)
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ControlDbContext>();
        var hash = MobileDeviceKey.Hash(key);
        var rows = await db.MobileDevices.Where(d => d.KeyHash == hash)
            .ExecuteUpdateAsync(s => s.SetProperty(d => d.LastSeenAt, value));
        rows.Should().Be(1);
    }
}
