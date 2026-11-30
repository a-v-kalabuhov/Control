using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Wintime.Control.Core.Interfaces;
using Wintime.Control.Infrastructure.Data;
using Wintime.Control.Infrastructure.Services;

namespace Wintime.Control.Tests.Integration.Infrastructure;

/// <summary>
/// Общая замена сервисов для тестовых WebApplicationFactory: строка подключения
/// на контейнер, отключение MQTT, no-op эмулятор. Используется и обычными
/// фабриками классов, и инициализационным хостом эталонной БД.
/// </summary>
internal static class IntegrationTestHostConfiguration
{
    public static void Configure(IWebHostBuilder builder, string connectionString)
    {
        builder.UseEnvironment("Test");

        builder.ConfigureAppConfiguration((_, config) =>
            config.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["TelemetryDashboard:MaxPoints"] = "3"
            }));

        builder.ConfigureServices(services =>
        {
            var dbDescriptor = services.SingleOrDefault(d =>
                d.ServiceType == typeof(DbContextOptions<ControlDbContext>));
            if (dbDescriptor != null)
                services.Remove(dbDescriptor);

            services.AddDbContext<ControlDbContext>(options =>
                options.UseNpgsql(connectionString)
                       .AddInterceptors(new TelemetryTableSqlProbe.Interceptor()));

            RemoveHostedServicesByName(services, "MqttBackgroundService");

            var emulatorDescriptor = services.SingleOrDefault(d =>
                d.ServiceType == typeof(IEmulatorControlService));
            if (emulatorDescriptor != null)
                services.Remove(emulatorDescriptor);
            services.AddSingleton<IEmulatorControlService, NoOpEmulatorControlService>();
        });
    }

    private static void RemoveHostedServicesByName(IServiceCollection services, params string[] typeNames)
    {
        var toRemove = services
            .Where(d => d.ImplementationType?.Name is { } name && typeNames.Contains(name))
            .ToList();
        foreach (var descriptor in toRemove)
            services.Remove(descriptor);
    }
}
