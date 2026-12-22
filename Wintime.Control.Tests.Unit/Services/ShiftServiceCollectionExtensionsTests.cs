using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Wintime.Control.Core.Interfaces;
using Wintime.Control.Infrastructure.Cache;
using Wintime.Control.Infrastructure.Data;
using Wintime.Control.Infrastructure.Services;
using Wintime.Control.Shared.Settings;

namespace Wintime.Control.Tests.Unit.Services;

public class ShiftServiceCollectionExtensionsTests
{
    [Fact]
    public void AddShiftServices_ResolvesShiftServicesWithCallerProvidedDependencies()
    {
        // Соединение не открывается: проверяется только граф зависимостей
        var services = new ServiceCollection();
        services.AddDbContext<ControlDbContext>(o => o.UseNpgsql("Host=localhost;Database=unused"));
        services.AddScoped<IFactoryClock, FactoryClock>();
        services.AddSingleton<IImmStatusCache, MemoryImmStatusCache>();
        services.AddOptions<DowntimeSettings>();
        services.AddShiftServices();

        using var provider = services.BuildServiceProvider(
            new ServiceProviderOptions { ValidateOnBuild = true, ValidateScopes = true });
        using var scope = provider.CreateScope();
        var sp = scope.ServiceProvider;

        sp.GetRequiredService<IShiftPlanService>().Should().NotBeNull();
        sp.GetRequiredService<IShiftPlanMaterializer>().Should().NotBeNull();
        sp.GetRequiredService<IShiftStaffingService>().Should().NotBeNull();
        sp.GetRequiredService<IShiftClosureService>().Should().NotBeNull();
        sp.GetRequiredService<IShiftClosureIndicatorService>().Should().NotBeNull();
        sp.GetRequiredService<IShiftDefaultLeadService>().Should().NotBeNull();
        sp.GetRequiredService<IShiftLeadFallbackProvider>().Should().NotBeNull();
        sp.GetRequiredService<ShiftClosureReadModelLoader>().Should().NotBeNull();
        sp.GetRequiredService<IEffectiveStatusHistoryService>().Should().NotBeNull();
        sp.GetRequiredService<ITaskResultsService>().Should().NotBeNull();
    }

    [Fact]
    public void AddShiftServices_DoesNotRegisterClock()
    {
        var services = new ServiceCollection().AddShiftServices();

        services.Should().NotContain(d => d.ServiceType == typeof(IFactoryClock));
    }
}
