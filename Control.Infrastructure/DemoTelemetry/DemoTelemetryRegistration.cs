using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Control.Infrastructure.DemoTelemetry;

/// <summary>Что вышло из двух флагов демо-телеметрии.</summary>
public enum DemoTelemetryActivation
{
    /// <summary><c>DemoTelemetry:Enabled</c> не включён.</summary>
    Off,

    /// <summary>Включено на установке без <c>DemoMode</c>: служба не регистрируется.</summary>
    BlockedByDemoMode,

    On
}

public static class DemoTelemetryRegistration
{
    /// <summary>Регистрирует службу только при <c>DemoMode=true</c> и <c>DemoTelemetry:Enabled=true</c>.</summary>
    public static DemoTelemetryActivation AddDemoTelemetry(
        this IServiceCollection services, IConfiguration configuration)
    {
        if (!configuration.GetValue<bool>("DemoTelemetry:Enabled")) return DemoTelemetryActivation.Off;
        if (!configuration.GetValue<bool>("DemoMode")) return DemoTelemetryActivation.BlockedByDemoMode;

        services.AddSingleton<IDemoTelemetrySource, DemoTelemetrySource>();
        services.AddSingleton<IDemoTelemetryPublisher, DemoTelemetryPublisher>();
        services.AddHostedService<DemoTelemetryService>();

        return DemoTelemetryActivation.On;
    }
}
