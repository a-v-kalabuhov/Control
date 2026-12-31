using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using FluentAssertions;
using Control.Core.Enums;
using Control.Tests.Integration.Infrastructure;
using Xunit;
using Task = System.Threading.Tasks.Task;

namespace Control.Tests.Integration.MobileDevices;

/// <summary>BL-86: правка учётной записи сотрудника завершает его сессии на устройствах.</summary>
[Collection("Integration")]
public class PersonnelMobileSessionTests : IClassFixture<IntegrationTestFactory>
{
    private const string ProbeUrl = "/api/notifications/poll";

    private readonly IntegrationTestFactory _factory;

    public PersonnelMobileSessionTests(IntegrationTestFactory factory) => _factory = factory;

    private sealed record Session(string Key, string Token);

    private async Task<Session> ApprovedAsync(MobileUser user)
    {
        var key = MobileDeviceTestApi.NewKey();
        return new Session(key, await _factory.ApprovedTokenAsync(key, user));
    }

    private async Task<HttpStatusCode> ProbeAsync(string token)
    {
        var client = _factory.CreateClient();
        AuthHelper.SetBearerToken(client, token);
        return (await client.GetAsync(ProbeUrl)).StatusCode;
    }

    private async Task<HttpStatusCode> UpdateAsync(MobileUser user, object body)
    {
        var client = _factory.CreateClient();
        var token = await AuthHelper.GetTokenAsync(client, "test_manager", "Manager123!");
        AuthHelper.SetBearerToken(client, token!);
        return (await client.PutAsJsonAsync($"/api/personnel/{user.Id}", body)).StatusCode;
    }

    private async Task AssertSessionAliveAsync(Session session)
    {
        (await _factory.FindDeviceAsync(session.Key))!.SessionId.Should().NotBeNull();
        (await ProbeAsync(session.Token)).Should().Be(HttpStatusCode.OK);
    }

    [Theory]
    [InlineData("deactivate")]
    [InlineData("remove-login")]
    [InlineData("change-login")]
    [InlineData("password")]
    [InlineData("role")]
    public async Task Account_change_ends_sessions_on_all_devices_of_the_user(string change)
    {
        var user = await _factory.CreateMobileUserAsync();
        var other = await _factory.CreateMobileUserAsync();
        var first = await ApprovedAsync(user);
        var second = await ApprovedAsync(user);
        var foreign = await ApprovedAsync(other);
        // Устройство, на котором после первого сотрудника вошёл другой.
        var handedOver = await ApprovedAsync(user);
        handedOver = handedOver with { Token = await _factory.ApprovedTokenAsync(handedOver.Key, other) };

        object body = change switch
        {
            "deactivate" => new { isActive = false },
            "remove-login" => new { login = "" },
            "change-login" => new { login = $"m_{Guid.NewGuid():N}" },
            "password" => new { password = "N3wPassw0rd!" },
            _ => new { role = nameof(UserRole.ShiftLead) }
        };

        (await UpdateAsync(user, body)).Should().Be(HttpStatusCode.NoContent);

        foreach (var session in new[] { first, second })
        {
            var device = (await _factory.FindDeviceAsync(session.Key))!;
            device.SessionId.Should().BeNull();
            device.Status.Should().Be(MobileDeviceStatus.Approved);
            (await ProbeAsync(session.Token)).Should().Be(HttpStatusCode.Unauthorized);
        }

        await AssertSessionAliveAsync(foreign);
        await AssertSessionAliveAsync(handedOver);
    }

    [Fact]
    public async Task After_password_change_only_new_password_signs_in()
    {
        var user = await _factory.CreateMobileUserAsync();
        var session = await ApprovedAsync(user);
        const string newPassword = "N3wPassw0rd!";

        (await UpdateAsync(user, new { password = newPassword })).Should().Be(HttpStatusCode.NoContent);

        var client = _factory.CreateClient();
        (await client.MobileLoginAsync(session.Key, user)).StatusCode.Should().Be(HttpStatusCode.Unauthorized);

        var response = await client.MobileLoginAsync(session.Key, user, newPassword);
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        (await response.Content.ReadFromJsonAsync<JsonElement>())
            .GetProperty("status").GetString().Should().Be(nameof(MobileDeviceStatus.Approved));
    }

    [Theory]
    [InlineData("profile", HttpStatusCode.NoContent)]
    [InlineData("whole-form", HttpStatusCode.NoContent)]
    [InlineData("weak-password", HttpStatusCode.BadRequest)]
    public async Task Edit_without_account_change_keeps_session(string edit, HttpStatusCode expected)
    {
        var user = await _factory.CreateMobileUserAsync();
        var session = await ApprovedAsync(user);

        object body = edit switch
        {
            "profile" => new { fullName = "Новое Имя", qualification = "5 разряд" },
            "whole-form" => new
            {
                fullName = "Новое Имя",
                login = user.Login,
                role = nameof(UserRole.Adjuster),
                isActive = true
            },
            _ => new { password = "abc" }
        };

        (await UpdateAsync(user, body)).Should().Be(expected);

        await AssertSessionAliveAsync(session);
    }
}
