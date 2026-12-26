using Control.Infrastructure.DemoTelemetry;
using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Control.Tests.Unit.DemoTelemetry;

public class DemoTelemetryRegistrationTests
{
    [Theory]
    [InlineData("true", "true", DemoTelemetryActivation.On, 1)]
    [InlineData("false", "true", DemoTelemetryActivation.BlockedByDemoMode, 0)]
    [InlineData(null, "true", DemoTelemetryActivation.BlockedByDemoMode, 0)]
    [InlineData("true", "false", DemoTelemetryActivation.Off, 0)]
    [InlineData("true", null, DemoTelemetryActivation.Off, 0)]
    public void Both_flags_are_required(string? demoMode, string? enabled, DemoTelemetryActivation expected, int hosted)
    {
        var services = new ServiceCollection();

        services.AddDemoTelemetry(Config(demoMode, enabled)).Should().Be(expected);

        services.Count(d => d.ServiceType == typeof(IHostedService)).Should().Be(hosted);
    }

    private static IConfiguration Config(string? demoMode, string? enabled) => new ConfigurationBuilder()
        .AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["DemoMode"] = demoMode,
            ["DemoTelemetry:Enabled"] = enabled
        })
        .Build();
}
