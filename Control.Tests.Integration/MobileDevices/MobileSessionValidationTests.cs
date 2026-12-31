using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Json;
using FluentAssertions;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Control.Core.DTOs.MobileDevices;
using Control.Core.Entities;
using Control.Core.Enums;
using Control.Core.Interfaces;
using Control.Core.MobileDevices;
using Control.Infrastructure.Auth;
using Control.Infrastructure.Data;
using Control.Shared.Constants;
using Control.Tests.Integration.Infrastructure;
using Xunit;
using Task = System.Threading.Tasks.Task;

namespace Control.Tests.Integration.MobileDevices;

/// <summary>BL-86: сверка сессии устройства при каждом запросе.</summary>
[Collection("Integration")]
public class MobileSessionValidationTests : IClassFixture<IntegrationTestFactory>
{
    private const string ProbeUrl = "/api/notifications/poll";

    private readonly IntegrationTestFactory _factory;

    public MobileSessionValidationTests(IntegrationTestFactory factory) => _factory = factory;

    private async Task<(MobileUser User, string Key, string Token)> ApprovedAsync()
    {
        var user = await _factory.CreateMobileUserAsync();
        var key = MobileDeviceTestApi.NewKey();
        return (user, key, await _factory.ApprovedTokenAsync(key, user));
    }

    private async Task<HttpStatusCode> ProbeAsync(string token)
    {
        var client = _factory.CreateClient();
        AuthHelper.SetBearerToken(client, token);
        return (await client.GetAsync(ProbeUrl)).StatusCode;
    }

    [Fact]
    public async Task Approved_device_with_current_session_is_accepted()
    {
        var (_, _, token) = await ApprovedAsync();

        (await ProbeAsync(token)).Should().Be(HttpStatusCode.OK);
    }

    [Theory]
    [InlineData("blocked")]
    [InlineData("deleted")]
    [InlineData("logout")]
    [InlineData("relogin")]
    public async Task Issued_token_stops_working_immediately(string reason)
    {
        var (user, key, token) = await ApprovedAsync();
        (await ProbeAsync(token)).Should().Be(HttpStatusCode.OK);
        var client = _factory.CreateClient();
        string? newToken = null;

        switch (reason)
        {
            case "blocked":
                await _factory.SetDeviceStatusAsync(key, MobileDeviceStatus.Blocked);
                break;
            case "deleted":
                await WithDbAsync(async db =>
                {
                    var hash = MobileDeviceKey.Hash(key);
                    (await db.MobileDevices.Where(d => d.KeyHash == hash).ExecuteDeleteAsync()).Should().Be(1);
                });
                break;
            case "logout":
                (await client.MobileLogoutAsync(key)).EnsureSuccessStatusCode();
                break;
            default:
                var login = await client.MobileLoginAsync(key, user);
                login.EnsureSuccessStatusCode();
                newToken = (await login.Content.ReadFromJsonAsync<JsonElement>())
                    .GetProperty("accessToken").GetString();
                break;
        }

        (await ProbeAsync(token)).Should().Be(HttpStatusCode.Unauthorized);
        if (newToken != null)
            (await ProbeAsync(newToken)).Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task Pending_device_with_same_session_is_unauthorized()
    {
        var (_, key, token) = await ApprovedAsync();

        await _factory.SetDeviceStatusAsync(key, MobileDeviceStatus.Pending);

        (await ProbeAsync(token)).Should().Be(HttpStatusCode.Unauthorized);
    }

    [Theory]
    [InlineData("device-only")]
    [InlineData("session-only")]
    [InlineData("device-not-guid")]
    [InlineData("session-not-guid")]
    public async Task Incomplete_or_malformed_claims_are_unauthorized(string variant)
    {
        var (user, key, _) = await ApprovedAsync();
        var device = (await _factory.FindDeviceAsync(key))!;
        var deviceClaim = new Claim(MobileDeviceClaims.DeviceId, device.Id.ToString());
        var sessionClaim = new Claim(MobileDeviceClaims.SessionId, device.SessionId!.Value.ToString());
        var claims = variant switch
        {
            "device-only" => new[] { deviceClaim },
            "session-only" => new[] { sessionClaim },
            "device-not-guid" => new[] { new Claim(MobileDeviceClaims.DeviceId, "x"), sessionClaim },
            _ => new[] { deviceClaim, new Claim(MobileDeviceClaims.SessionId, "x") }
        };

        string token;
        using (var scope = _factory.Services.CreateScope())
        {
            var entity = await scope.ServiceProvider.GetRequiredService<UserManager<User>>()
                .FindByIdAsync(user.Id);
            token = scope.ServiceProvider.GetRequiredService<IJwtTokenService>()
                .GenerateAccessToken(entity!, claims);
        }

        (await ProbeAsync(token)).Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task Stale_last_seen_is_refreshed_by_request()
    {
        var (_, key, token) = await ApprovedAsync();
        await SetLastSeenAsync(key, DateTime.UtcNow.AddMinutes(-5));

        (await ProbeAsync(token)).Should().Be(HttpStatusCode.OK);

        (await _factory.FindDeviceAsync(key))!.LastSeenAt.Should()
            .BeCloseTo(DateTime.UtcNow, TimeSpan.FromMinutes(1));
    }

    [Fact]
    public async Task Recent_last_seen_is_not_rewritten_by_request()
    {
        var (_, key, token) = await ApprovedAsync();
        await SetLastSeenAsync(key, DateTime.UtcNow.AddSeconds(-10));
        var before = (await _factory.FindDeviceAsync(key))!.LastSeenAt;

        (await ProbeAsync(token)).Should().Be(HttpStatusCode.OK);

        (await _factory.FindDeviceAsync(key))!.LastSeenAt.Should().Be(before);
    }

    [Fact]
    public async Task Failed_last_seen_write_does_not_fail_request()
    {
        var (_, key, token) = await ApprovedAsync();
        await SetLastSeenAsync(key, DateTime.UtcNow.AddMinutes(-5));
        var before = (await _factory.FindDeviceAsync(key))!.LastSeenAt;

        await WithDbAsync(db => db.Database.ExecuteSqlRawAsync("""
            CREATE FUNCTION fail_device_update() RETURNS trigger LANGUAGE plpgsql
                AS $$ BEGIN RAISE EXCEPTION 'test failure'; END $$;
            CREATE TRIGGER fail_device_update BEFORE UPDATE ON "MobileDevices"
                FOR EACH ROW EXECUTE FUNCTION fail_device_update();
            """));
        try
        {
            (await ProbeAsync(token)).Should().Be(HttpStatusCode.OK);
        }
        finally
        {
            await WithDbAsync(db => db.Database.ExecuteSqlRawAsync("""
                DROP TRIGGER fail_device_update ON "MobileDevices";
                DROP FUNCTION fail_device_update();
                """));
        }

        (await _factory.FindDeviceAsync(key))!.LastSeenAt.Should().Be(before);
    }

    [Fact]
    public async Task Cancelled_last_seen_write_is_not_reported_as_write_failure()
    {
        var (_, key, _) = await ApprovedAsync();
        await SetLastSeenAsync(key, DateTime.UtcNow.AddMinutes(-5));
        var device = (await _factory.FindDeviceAsync(key))!;

        await WithDbAsync(db => db.Database.ExecuteSqlRawAsync("""
            CREATE FUNCTION slow_device_update() RETURNS trigger LANGUAGE plpgsql
                AS $$ BEGIN PERFORM pg_sleep(30); RETURN NEW; END $$;
            CREATE TRIGGER slow_device_update BEFORE UPDATE ON "MobileDevices"
                FOR EACH ROW EXECUTE FUNCTION slow_device_update();
            """));
        try
        {
            using var scope = _factory.Services.CreateScope();
            var service = scope.ServiceProvider.GetRequiredService<IMobileAuthService>();
            // Отмена должна прийти, когда запрос уже ждёт в UPDATE, а не в чтении устройства.
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(3));

            var act = () => service.ValidateSessionAsync(device.Id, device.SessionId!.Value, cts.Token);

            await act.Should().ThrowAsync<OperationCanceledException>();
        }
        finally
        {
            await WithDbAsync(db => db.Database.ExecuteSqlRawAsync("""
                DROP TRIGGER slow_device_update ON "MobileDevices";
                DROP FUNCTION slow_device_update();
                """));
        }
    }

    [Fact]
    public async Task Failed_session_check_is_server_error_not_unauthorized()
    {
        var (_, _, token) = await ApprovedAsync();
        using var broken = WithBrokenSessionCheck();
        var client = broken.CreateClient();
        AuthHelper.SetBearerToken(client, token);

        var response = await client.GetAsync(ProbeUrl);

        response.StatusCode.Should().Be(HttpStatusCode.InternalServerError);
    }

    [Fact]
    public async Task Browser_token_does_not_touch_session_check()
    {
        using var broken = WithBrokenSessionCheck();
        var client = broken.CreateClient();
        var token = await AuthHelper.GetTokenAsync(client, "test_adjuster", "Adjuster123!");
        AuthHelper.SetBearerToken(client, token!);

        var response = await client.GetAsync(ProbeUrl);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    private Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactory<Program> WithBrokenSessionCheck() =>
        _factory.WithWebHostBuilder(b => b.ConfigureTestServices(
            services => services.AddScoped<IMobileAuthService, BrokenMobileAuthService>()));

    private async Task WithDbAsync(Func<ControlDbContext, Task> action)
    {
        using var scope = _factory.Services.CreateScope();
        await action(scope.ServiceProvider.GetRequiredService<ControlDbContext>());
    }

    private Task SetLastSeenAsync(string key, DateTime value) => WithDbAsync(async db =>
    {
        var hash = MobileDeviceKey.Hash(key);
        var rows = await db.MobileDevices.Where(d => d.KeyHash == hash)
            .ExecuteUpdateAsync(s => s.SetProperty(d => d.LastSeenAt, value));
        rows.Should().Be(1);
    });

    private sealed class BrokenMobileAuthService : IMobileAuthService
    {
        public Task<bool> ValidateSessionAsync(Guid deviceId, Guid sessionId, CancellationToken ct) =>
            throw new InvalidOperationException("БД недоступна");

        public Task<MobileLoginResult> LoginAsync(MobileLoginRequestDto request, CancellationToken ct) =>
            throw new NotSupportedException();

        public Task<MobileSessionDto?> GetTokenAsync(string? deviceKey, string? appVersion, CancellationToken ct) =>
            throw new NotSupportedException();

        public Task LogoutAsync(string? deviceKey, CancellationToken ct) => throw new NotSupportedException();
    }
}
