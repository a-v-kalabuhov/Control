using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using FluentAssertions;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Control.Core.Entities;
using Control.Core.Enums;
using Control.Core.MobileDevices;
using Control.Infrastructure.Data;
using Control.Tests.Integration.Infrastructure;
using Task = System.Threading.Tasks.Task;

namespace Control.Tests.Integration.MobileDevices;

internal sealed record MobileUser(string Id, string Login, string Password);

/// <summary>BL-86: общий помощник тестов мобильных устройств.</summary>
internal static class MobileDeviceTestApi
{
    private const string Password = "Passw0rd!";

    public static string NewKey() => Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));

    public static async Task<MobileUser> CreateMobileUserAsync(
        this IntegrationTestFactory f, UserRole role = UserRole.Adjuster)
    {
        using var scope = f.Services.CreateScope();
        var userManager = scope.ServiceProvider.GetRequiredService<UserManager<User>>();
        var login = $"m_{Guid.NewGuid():N}";
        var user = new User
        {
            UserName = login,
            Email = $"{login}@control.local",
            FullName = "Мобильный Сотрудник",
            Role = role,
            IsActive = true
        };
        var result = await userManager.CreateAsync(user, Password);
        result.Succeeded.Should().BeTrue(string.Join("; ", result.Errors.Select(e => e.Description)));
        return new MobileUser(user.Id, login, Password);
    }

    public static Task<HttpResponseMessage> MobileLoginAsync(
        this HttpClient c, string key, MobileUser user, string? password = null,
        string? name = "Планшет 1", string? model = "Samsung Galaxy Tab A8",
        string? osVersion = "14", string? appVersion = "1.0.0") =>
        c.PostAsJsonAsync("/api/mobile/login", new
        {
            deviceKey = key,
            login = user.Login,
            password = password ?? user.Password,
            name,
            model,
            osVersion,
            appVersion
        });

    public static Task<HttpResponseMessage> MobileTokenAsync(
        this HttpClient c, string key, string? appVersion = "1.0.0") =>
        c.PostAsJsonAsync("/api/mobile/token", new { deviceKey = key, appVersion });

    public static Task<HttpResponseMessage> MobileLogoutAsync(this HttpClient c, string key) =>
        c.PostAsJsonAsync("/api/mobile/logout", new { deviceKey = key });

    public static async Task<MobileDevice?> FindDeviceAsync(this IntegrationTestFactory f, string key)
    {
        using var scope = f.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ControlDbContext>();
        var hash = MobileDeviceKey.Hash(key);
        return await db.MobileDevices.AsNoTracking().SingleOrDefaultAsync(d => d.KeyHash == hash);
    }

    public static async Task SetDeviceStatusAsync(
        this IntegrationTestFactory f, string key, MobileDeviceStatus status)
    {
        using var scope = f.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ControlDbContext>();
        var hash = MobileDeviceKey.Hash(key);
        var devices = db.MobileDevices.Where(d => d.KeyHash == hash);
        var rows = status == MobileDeviceStatus.Blocked
            ? await devices.ExecuteUpdateAsync(s => s
                .SetProperty(d => d.Status, status)
                .SetProperty(d => d.SessionId, (Guid?)null))
            : await devices.ExecuteUpdateAsync(s => s.SetProperty(d => d.Status, status));
        rows.Should().Be(1);
    }

    public static async Task<string> ApprovedTokenAsync(
        this IntegrationTestFactory f, string key, MobileUser user)
    {
        var client = f.CreateClient();
        (await client.MobileLoginAsync(key, user)).EnsureSuccessStatusCode();
        await f.SetDeviceStatusAsync(key, MobileDeviceStatus.Approved);

        var response = await client.MobileTokenAsync(key);
        response.EnsureSuccessStatusCode();
        var json = await response.Content.ReadFromJsonAsync<JsonElement>();
        return json.GetProperty("accessToken").GetString()!;
    }
}
