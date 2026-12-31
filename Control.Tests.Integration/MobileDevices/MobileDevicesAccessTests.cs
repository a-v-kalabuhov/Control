using System.Net;
using System.Net.Http.Json;
using FluentAssertions;
using Control.Core.Enums;
using Control.Tests.Integration.Infrastructure;
using Control.Tests.Integration.Notifications;
using Xunit;
using Task = System.Threading.Tasks.Task;

namespace Control.Tests.Integration.MobileDevices;

/// <summary>BL-86: устройствами управляют только Manager и Admin.</summary>
[Collection("Integration")]
public class MobileDevicesAccessTests : IClassFixture<IntegrationTestFactory>
{
    private const string Url = "/api/mobile-devices";

    private readonly IntegrationTestFactory _factory;

    public MobileDevicesAccessTests(IntegrationTestFactory factory) => _factory = factory;

    private static async Task<HttpStatusCode[]> AllEndpointsAsync(HttpClient client)
    {
        var id = Guid.NewGuid();
        return
        [
            (await client.GetAsync(Url)).StatusCode,
            (await client.GetAsync($"{Url}/pending-count")).StatusCode,
            (await client.PostAsync($"{Url}/{id}/approve", null)).StatusCode,
            (await client.PostAsync($"{Url}/{id}/block", null)).StatusCode,
            (await client.PutAsJsonAsync($"{Url}/{id}/note", new { note = "x" })).StatusCode,
            (await client.DeleteAsync($"{Url}/{id}")).StatusCode
        ];
    }

    [Theory]
    [InlineData(UserRole.Adjuster)]
    [InlineData(UserRole.ShiftLead)]
    [InlineData(UserRole.Observer)]
    [InlineData(UserRole.Operator)]
    [InlineData(UserRole.Emulator)]
    public async Task Other_roles_are_forbidden(UserRole role)
    {
        var (_, client) = await _factory.SignInAsync(role);

        (await AllEndpointsAsync(client)).Should().HaveCount(6)
            .And.AllBeEquivalentTo(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task Anonymous_is_unauthorized()
    {
        (await AllEndpointsAsync(_factory.CreateClient())).Should().AllBeEquivalentTo(HttpStatusCode.Unauthorized);
    }

    [Theory]
    [InlineData(UserRole.Manager)]
    [InlineData(UserRole.Admin)]
    public async Task Managers_read_the_list(UserRole role)
    {
        var (_, client) = await _factory.SignInAsync(role);

        (await client.GetAsync(Url)).StatusCode.Should().Be(HttpStatusCode.OK);
        (await client.GetAsync($"{Url}/pending-count")).StatusCode.Should().Be(HttpStatusCode.OK);
    }
}
