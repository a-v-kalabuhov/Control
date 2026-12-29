using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using FluentAssertions;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Control.Core.Entities;
using Control.Core.Enums;
using Control.Infrastructure.Data;
using Control.Tests.Integration.Infrastructure;
using Xunit;
using Task = System.Threading.Tasks.Task;

namespace Control.Tests.Integration.Settings;

/// <summary>MUN-09: GET/PUT /api/settings/notifications — умолчания, сохранение, пределы, права.</summary>
[Collection("Integration")]
public class NotificationSettingsApiTests : IClassFixture<IntegrationTestFactory>
{
    private const string Url = "/api/settings/notifications";
    private const string AdminPassword = "Admin123!";
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private readonly IntegrationTestFactory _factory;
    public NotificationSettingsApiTests(IntegrationTestFactory factory) => _factory = factory;

    private async Task<HttpClient> ClientAsync(string login, string password)
    {
        var client = _factory.CreateClient();
        var token = await AuthHelper.GetTokenAsync(client, login, password);
        AuthHelper.SetBearerToken(client, token!);
        return client;
    }

    /// <summary>В общем сиде активного админа нет — создаётся свой.</summary>
    private async Task<HttpClient> AdminClientAsync()
    {
        var login = $"u_{Guid.NewGuid():N}";
        using (var scope = _factory.Services.CreateScope())
        {
            var users = scope.ServiceProvider.GetRequiredService<UserManager<User>>();
            var result = await users.CreateAsync(new User
            {
                UserName = login,
                Email = $"{login}@test.local",
                FullName = "Notification Admin",
                Role = UserRole.Admin,
                IsActive = true
            }, AdminPassword);
            result.Succeeded.Should().BeTrue();
        }
        return await ClientAsync(login, AdminPassword);
    }

    [Fact]
    public async Task Admin_reads_defaults_and_saves_new_values()
    {
        var client = await AdminClientAsync();

        var initial = await client.GetFromJsonAsync<JsonElement>(Url, JsonOptions);
        initial.GetProperty("retentionDays").GetInt32().Should().Be(90);
        initial.GetProperty("setupOutputThresholdMinutes").GetInt32().Should().Be(30);
        initial.TryGetProperty("casesFrom", out _).Should().BeFalse();
        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ControlDbContext>();
            (await db.NotificationSettings.AsNoTracking().SingleAsync()).CasesFrom.Should().NotBeNull();
        }

        var resp = await client.PutAsJsonAsync(Url, new { retentionDays = 30, setupOutputThresholdMinutes = 45 });

        resp.StatusCode.Should().Be(HttpStatusCode.OK);
        var saved = await client.GetFromJsonAsync<JsonElement>(Url, JsonOptions);
        saved.GetProperty("retentionDays").GetInt32().Should().Be(30);
        saved.GetProperty("setupOutputThresholdMinutes").GetInt32().Should().Be(45);
        saved.GetProperty("updatedAt").ValueKind.Should().Be(JsonValueKind.String);
    }

    [Theory]
    [InlineData(0, 30)]
    [InlineData(366, 30)]
    [InlineData(90, 4)]
    [InlineData(90, 241)]
    public async Task Put_out_of_range_returns_400(int retentionDays, int thresholdMinutes)
    {
        var client = await AdminClientAsync();

        var resp = await client.PutAsJsonAsync(Url,
            new { retentionDays, setupOutputThresholdMinutes = thresholdMinutes });

        resp.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Theory]
    [InlineData("test_manager", "Manager123!")]
    [InlineData("test_adjuster", "Adjuster123!")]
    public async Task Non_admin_gets_403(string login, string password)
    {
        var client = await ClientAsync(login, password);

        (await client.GetAsync(Url)).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await client.PutAsJsonAsync(Url, new { retentionDays = 30, setupOutputThresholdMinutes = 45 }))
            .StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }
}
