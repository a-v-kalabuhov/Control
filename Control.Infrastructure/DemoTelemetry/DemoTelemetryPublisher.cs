using Control.Infrastructure.MQTT;
using Control.Shared.Settings;
using Microsoft.Extensions.Options;
using MQTTnet;
using MQTTnet.Protocol;

namespace Control.Infrastructure.DemoTelemetry;

/// <summary>Отправка демо-телеметрии в брокер.</summary>
public interface IDemoTelemetryPublisher
{
    /// <summary>Подключается при необходимости; <c>false</c> — брокера нет, без исключения.</summary>
    Task<bool> EnsureConnectedAsync(CancellationToken ct);

    /// <summary>Публикует телеметрию ТПА; сбой — исключение.</summary>
    Task PublishAsync(Guid immId, string payload, CancellationToken ct);
}

/// <summary>Собственный MQTT-клиент эмулятора: общий клиент API он не трогает.</summary>
public sealed class DemoTelemetryPublisher : IDemoTelemetryPublisher, IAsyncDisposable
{
    private static readonly TimeSpan OperationTimeout = TimeSpan.FromSeconds(5);

    private readonly IMqttClient _client;
    private readonly MqttClientOptions _options;
    private readonly TimeSpan _reconnectDelay;
    private readonly TimeProvider _time;
    private DateTimeOffset _nextAttempt = DateTimeOffset.MinValue;

    public DemoTelemetryPublisher(IControlMqttClientFactory factory, IOptions<MqttSettings> settings, TimeProvider time)
    {
        var mqtt = settings.Value;
        var builder = new MqttClientOptionsBuilder()
            .WithTcpServer(mqtt.BrokerUrl, mqtt.Port)
            .WithClientId($"{mqtt.ClientId}-demo-{Guid.NewGuid().ToString("N")[..8]}")
            .WithCleanSession()
            .WithKeepAlivePeriod(TimeSpan.FromSeconds(30));

        if (!string.IsNullOrEmpty(mqtt.Username))
            builder.WithCredentials(mqtt.Username, mqtt.Password ?? string.Empty);

        _options = builder.Build();
        _reconnectDelay = TimeSpan.FromSeconds(mqtt.ReconnectDelaySeconds);
        _time = time;
        _client = factory.CreateClient();
    }

    public async Task<bool> EnsureConnectedAsync(CancellationToken ct)
    {
        if (_client.IsConnected) return true;

        var now = _time.GetUtcNow();
        if (now < _nextAttempt) return false;
        _nextAttempt = now + _reconnectDelay;

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(OperationTimeout);
        try
        {
            await _client.ConnectAsync(_options, timeout.Token);
        }
        catch (Exception) when (!ct.IsCancellationRequested)
        {
            return false;
        }

        // Отказ брокера (например, в авторизации) приходит кодом ответа, а не исключением.
        return _client.IsConnected;
    }

    public async Task PublishAsync(Guid immId, string payload, CancellationToken ct)
    {
        var message = new MqttApplicationMessageBuilder()
            .WithTopic(DemoTelemetryPayload.Topic(immId))
            .WithPayload(payload)
            .WithQualityOfServiceLevel(MqttQualityOfServiceLevel.AtLeastOnce)
            .WithRetainFlag(false)
            .Build();

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(OperationTimeout);
        var result = await _client.PublishAsync(message, timeout.Token);
        if (!result.IsSuccess)
            throw new InvalidOperationException($"Брокер отклонил публикацию: {result.ReasonCode}");
    }

    public async ValueTask DisposeAsync()
    {
        try
        {
            if (_client.IsConnected)
            {
                using var timeout = new CancellationTokenSource(OperationTimeout);
                await _client.DisconnectAsync(new MqttClientDisconnectOptions(), timeout.Token);
            }
        }
        catch (Exception)
        {
            // Приложение завершается: брокер мог уже исчезнуть.
        }
        finally
        {
            _client.Dispose();
        }
    }
}
