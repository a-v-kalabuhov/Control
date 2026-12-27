using Microsoft.Extensions.DependencyInjection;
using Control.Core.Interfaces;

namespace Control.Infrastructure.Services;

/// <summary>
/// Сервисы смен (план, состав литейщиков, сменный рапорт) и их прямые зависимости.
/// Общий список для API и Control.DemoTools, чтобы регистрации не разошлись (BL-51).
/// IFactoryClock, IImmStatusCache, IOptions&lt;DowntimeSettings&gt; и ControlDbContext регистрирует
/// вызывающий код: у API и утилиты они разные (утилита подменяет часы).
/// </summary>
public static class ShiftServiceCollectionExtensions
{
    public static IServiceCollection AddShiftServices(this IServiceCollection services)
    {
        services.AddScoped<IShiftDefaultLeadService, ShiftDefaultLeadService>();
        services.AddScoped<IShiftLeadFallbackProvider, ShiftLeadFallbackProvider>();
        services.AddScoped<IShiftPlanMaterializer, ShiftPlanMaterializer>();
        services.AddScoped<IShiftPlanService, ShiftPlanService>();
        services.AddScoped<IShiftStaffingService, ShiftStaffingService>();
        services.AddScoped<ShiftClosureReadModelLoader>();
        services.AddScoped<IShiftClosureIndicatorService, ShiftClosureIndicatorService>();
        services.AddScoped<IShiftClosureService, ShiftClosureService>();
        services.AddScoped<IEffectiveStatusHistoryService, EffectiveStatusHistoryService>();
        services.AddScoped<ITaskResultsService, TaskResultsService>();
        services.AddScoped<ITaskOutputRecalculationService, TaskOutputRecalculationService>();
        return services;
    }
}
