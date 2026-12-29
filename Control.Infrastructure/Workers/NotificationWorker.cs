using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Control.Infrastructure.Notifications;
using Control.Shared.Settings;
using Task = System.Threading.Tasks.Task;

namespace Control.Infrastructure.Workers;

/// <summary>
/// MUN-09: раз в несколько секунд сверяет уведомления с состоянием цеха и не чаще раза в час удаляет
/// просроченные. По образцу <see cref="DowntimeDetectionWorker"/>.
/// </summary>
public class NotificationWorker : BackgroundService
{
    private static readonly TimeSpan CleanupInterval = TimeSpan.FromHours(1);

    private readonly IServiceScopeFactory _scopeFactory;
    private readonly NotificationWorkerSettings _settings;
    private readonly ILogger<NotificationWorker> _logger;

    // Пока сервер не работал, связь он не наблюдал: обрывы считаются не раньше его запуска.
    private readonly DateTime _watchStartedAtUtc = DateTime.UtcNow;
    private DateTime _cleanedAtUtc = DateTime.MinValue;

    public NotificationWorker(IServiceScopeFactory scopeFactory, IOptions<NotificationWorkerSettings> settings,
        ILogger<NotificationWorker> logger)
    {
        _scopeFactory = scopeFactory;
        _settings = settings.Value;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            await Task.Delay(TimeSpan.FromSeconds(_settings.PollingIntervalSeconds), stoppingToken);
            try
            {
                await RunOnceAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "NotificationWorker iteration failed");
            }
        }
    }

    public async Task RunOnceAsync(CancellationToken ct)
    {
        using var scope = _scopeFactory.CreateScope();
        var reconciler = scope.ServiceProvider.GetRequiredService<NotificationReconciler>();
        var now = DateTime.UtcNow;

        // Очистка раньше сверки и отдельно: ошибка сверки её не отменяет.
        if (now - _cleanedAtUtc >= CleanupInterval)
        {
            try
            {
                await reconciler.CleanupAsync(now, ct);
                _cleanedAtUtc = now;
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                _logger.LogError(ex, "NotificationWorker cleanup failed");
            }
        }

        await reconciler.RunAsync(now, _watchStartedAtUtc, ct);
    }
}
