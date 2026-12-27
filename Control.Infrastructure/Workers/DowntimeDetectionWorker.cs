using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Control.Core.Interfaces;
using Control.Shared.Settings;
using Task = System.Threading.Tasks.Task;

namespace Control.Infrastructure.Workers;

/// <summary>
/// Фоновый сервис, который при активном задании InProgress автоматически создаёт
/// запись простоя (Event типа Downtime), если ТПА дольше порога находится не в Auto и не в Offline (обрыв связи — не простой, ADR-0021),
/// и закрывает её при возврате в Auto. Правила — <see cref="IAutoDowntimeService"/>; смену статуса сразу
/// проверяет конвейер MQTT, воркер следит за порогом и сменой заданий. По образцу <see cref="ImmOfflineWorker"/>.
/// </summary>
public class DowntimeDetectionWorker : BackgroundService
{
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly IImmStatusCache _statusCache;
    private readonly DowntimeSettings _settings;
    private readonly ILogger<DowntimeDetectionWorker> _logger;

    public DowntimeDetectionWorker(
        IServiceScopeFactory scopeFactory,
        IImmStatusCache statusCache,
        IOptions<DowntimeSettings> settings,
        ILogger<DowntimeDetectionWorker> logger)
    {
        _scopeFactory = scopeFactory;
        _statusCache = statusCache;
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
            catch (Exception ex)
            {
                _logger.LogError(ex, "DowntimeDetectionWorker iteration failed");
            }
        }
    }

    /// <summary>Один проход опроса. Выделен для тестируемости.</summary>
    internal async Task RunOnceAsync(CancellationToken ct)
    {
        using var scope = _scopeFactory.CreateScope();
        var downtime = scope.ServiceProvider.GetRequiredService<IAutoDowntimeService>();

        foreach (var entry in _statusCache.GetAll())
        {
            try
            {
                await downtime.EvaluateAsync(entry.ImmId, ct);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "DowntimeDetectionWorker: обработка ТПА {ImmId} не удалась", entry.ImmId);
            }
        }
    }
}
