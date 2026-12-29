using Microsoft.Extensions.DependencyInjection;
using Control.Infrastructure.Workers;

namespace Control.Infrastructure.Notifications;

/// <summary>
/// MUN-09: сверка уведомлений и её фоновый обходчик. INotificationSettingsService, IFactoryClock,
/// IShiftLeadFallbackProvider, настройки и ControlDbContext регистрирует вызывающий код.
/// </summary>
public static class NotificationServiceCollectionExtensions
{
    public static IServiceCollection AddNotifications(this IServiceCollection services)
    {
        services.AddScoped<NotificationFactsLoader>();
        services.AddScoped<NotificationReconciler>();
        services.AddHostedService<NotificationWorker>();
        return services;
    }
}
