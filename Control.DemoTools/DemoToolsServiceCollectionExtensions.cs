using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Control.Core.Interfaces;
using Control.DemoTools.Running;
using Control.DemoTools.Time;
using Control.Infrastructure.Cache;
using Control.Infrastructure.Data;
using Control.Infrastructure.Services;
using Control.Shared.Settings;

namespace Control.DemoTools;

public static class DemoToolsServiceCollectionExtensions
{
    /// <summary>
    /// Сервисы смен — тот же AddShiftServices(), что у API; часы — DemoClock. IImmStatusCache и
    /// DowntimeSettings у API приходят из других блоков, здесь регистрируются явно (кеш пустой:
    /// живой статус ТПА утилите не нужен).
    /// </summary>
    public static IServiceCollection AddDemoTools(
        this IServiceCollection services, string connectionString, DemoRunOptions? options = null)
    {
        services.AddLogging(builder => builder
            .AddSimpleConsole(o => { o.SingleLine = true; o.TimestampFormat = "HH:mm:ss "; })
            .AddFilter("Microsoft.EntityFrameworkCore", LogLevel.Warning));
        services.AddDbContext<ControlDbContext>(o => o.UseNpgsql(connectionString));
        services.AddShiftServices();
        services.AddSingleton<DemoTime>();
        services.AddScoped<IFactoryClock, DemoClock>();
        services.AddSingleton<IImmStatusCache, MemoryImmStatusCache>();
        services.AddOptions<DowntimeSettings>();
        services.AddSingleton(options ?? new DemoRunOptions());
        services.AddSingleton<DemoOperationsRunner>();
        return services;
    }
}
