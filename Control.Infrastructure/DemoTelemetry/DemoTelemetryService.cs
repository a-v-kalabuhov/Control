using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Control.Infrastructure.DemoTelemetry;

/// <summary>
/// Держит все активные демо-ТПА на связи: читает БД, шагает автоматы и публикует телеметрию.
/// Новое состояние станка фиксируется только после успешной публикации.
/// </summary>
public sealed class DemoTelemetryService(
    IDemoTelemetrySource source,
    IDemoTelemetryPublisher publisher,
    TimeProvider time,
    ILogger<DemoTelemetryService> logger) : BackgroundService
{
    private static readonly TimeSpan TickPeriod = TimeSpan.FromMilliseconds(200);
    private static readonly TimeSpan ReadPeriod = TimeSpan.FromSeconds(2);

    private readonly Dictionary<Guid, DemoMachineState> _machines = [];
    private readonly Random _random = new();

    /// <summary><c>null</c> — снимка нет (старт или БД недоступна), публиковать нечего.</summary>
    private IReadOnlyList<DemoImmSnapshot>? _snapshot;
    private DateTime _nextReadUtc = DateTime.MinValue;
    private bool _brokerLost;
    private bool _databaseLost;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TickPeriod, time);
        var failing = false;
        try
        {
            do
            {
                try
                {
                    await TickAsync(stoppingToken);
                    failing = false;
                }
                catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
                {
                    if (!failing) logger.LogError(ex, "Демо-телеметрия: непредвиденная ошибка такта");
                    failing = true;
                }
            } while (await timer.WaitForNextTickAsync(stoppingToken));
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Штатная остановка.
        }
    }

    internal async Task TickAsync(CancellationToken ct)
    {
        if (!await publisher.EnsureConnectedAsync(ct))
        {
            BrokerLost(null);
            return;
        }

        var now = time.GetUtcNow().UtcDateTime;
        if (now >= _nextReadUtc
            || _snapshot is not null && _machines.Values.Any(m => DemoMachine.NeedsFreshSnapshot(m, now)))
        {
            await ReadAsync(now, ct);
        }

        if (_snapshot is null) return;
        if (_snapshot.Count == 0) BrokerRestored();

        foreach (var imm in _snapshot)
        {
            var (state, message) = DemoMachine.Step(_machines[imm.ImmId], imm, now, _random);
            if (message is not null)
            {
                try
                {
                    await publisher.PublishAsync(imm.ImmId, DemoTelemetryPayload.Serialize(message), ct);
                }
                catch (Exception ex) when (!ct.IsCancellationRequested)
                {
                    BrokerLost(ex);
                    return;
                }

                BrokerRestored();
                // Пауза между сообщениями отсчитывается от фактической отправки, а не от начала такта:
                // чтение БД и предыдущие публикации занимают время. Решения такта остаются по единому now.
                state = state with { PublishedAtUtc = time.GetUtcNow().UtcDateTime };
            }

            _machines[imm.ImmId] = state;
        }
    }

    private async Task ReadAsync(DateTime now, CancellationToken ct)
    {
        _nextReadUtc = now + ReadPeriod;
        try
        {
            var snapshot = await source.ReadAsync(ct);

            foreach (var gone in _machines.Keys.Except(snapshot.Select(s => s.ImmId)).ToList())
                _machines.Remove(gone);

            foreach (var imm in snapshot)
            {
                if (_machines.ContainsKey(imm.ImmId)) continue;
                var last = await source.ReadLastCycleAsync(imm.ImmId, ct);
                _machines[imm.ImmId] = DemoMachine.Restore(last, imm, _random);
            }

            _snapshot = snapshot;
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            _snapshot = null;
            if (!_databaseLost) logger.LogWarning(ex, "Демо-телеметрия: БД недоступна");
            _databaseLost = true;
            return;
        }

        if (_databaseLost) logger.LogInformation("Демо-телеметрия: БД снова доступна");
        _databaseLost = false;
    }

    private void BrokerLost(Exception? ex)
    {
        if (!_brokerLost) logger.LogWarning(ex, "Демо-телеметрия: MQTT-брокер недоступен");
        _brokerLost = true;
    }

    private void BrokerRestored()
    {
        if (_brokerLost) logger.LogInformation("Демо-телеметрия: связь с MQTT-брокером восстановлена");
        _brokerLost = false;
    }
}
