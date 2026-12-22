using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Wintime.Control.Core.Enums;
using Wintime.Control.Infrastructure.Data;
using Wintime.Control.Tests.Integration.Infrastructure;
using Xunit;

namespace Wintime.Control.Tests.Integration.Auth;

[Collection("Integration")]
public class DemoAccountsTests : IClassFixture<IntegrationTestFactory>
{
    private readonly IntegrationTestFactory _factory;

    public DemoAccountsTests(IntegrationTestFactory factory) => _factory = factory;

    [Fact]
    public async Task DemoMode_CreatesShiftLeadAccountThatCanLogIn()
    {
        var client = _factory.CreateClient();

        var token = await AuthHelper.GetTokenAsync(client, "shiftlead", "Shiftlead123!");

        token.Should().NotBeNullOrEmpty();
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ControlDbContext>();
        var user = await db.Users.AsNoTracking().SingleAsync(u => u.UserName == "shiftlead");
        user.Role.Should().Be(UserRole.ShiftLead);
        user.FullName.Should().Be("Старший смены Тестовый");
        user.IsActive.Should().BeTrue();
    }
}
