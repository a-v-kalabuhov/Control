using System.Net;
using System.Net.Http.Json;
using FluentAssertions;
using Control.Core.Enums;
using Control.Tests.Integration.Infrastructure;
using Xunit;
using Task = System.Threading.Tasks.Task;

namespace Control.Tests.Integration.Notifications;

/// <summary>MUN-09: кому открыты уведомления и подписки.</summary>
[Collection("Integration")]
public class NotificationAccessTests : IClassFixture<IntegrationTestFactory>
{
    private readonly IntegrationTestFactory _factory;
    public NotificationAccessTests(IntegrationTestFactory factory) => _factory = factory;

    private static async Task<HttpStatusCode[]> AllEndpointsAsync(HttpClient client) =>
    [
        (await client.GetAsync("/api/notifications")).StatusCode,
        (await client.GetAsync("/api/notifications/poll")).StatusCode,
        (await client.PostAsync("/api/notifications/1/read", null)).StatusCode,
        (await client.GetAsync("/api/notifications/subscriptions")).StatusCode,
        (await client.PutAsJsonAsync("/api/notifications/subscriptions/Downtime", new { isEnabled = true })).StatusCode
    ];

    [Theory]
    [InlineData(UserRole.Observer)]
    [InlineData(UserRole.Operator)]
    [InlineData(UserRole.Emulator)]
    public async Task Non_recipients_are_forbidden(UserRole role)
    {
        var (_, client) = await _factory.SignInAsync(role);

        (await AllEndpointsAsync(client)).Should().AllBeEquivalentTo(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task Anonymous_is_unauthorized()
    {
        (await AllEndpointsAsync(_factory.CreateClient())).Should().AllBeEquivalentTo(HttpStatusCode.Unauthorized);
    }

    [Theory]
    [InlineData(UserRole.Adjuster)]
    [InlineData(UserRole.ShiftLead)]
    public async Task Workers_read_notifications_but_have_no_subscriptions(UserRole role)
    {
        var (_, client) = await _factory.SignInAsync(role);

        (await AllEndpointsAsync(client)).Should().Equal(HttpStatusCode.OK, HttpStatusCode.OK,
            HttpStatusCode.NotFound, HttpStatusCode.Forbidden, HttpStatusCode.Forbidden);
    }
}
