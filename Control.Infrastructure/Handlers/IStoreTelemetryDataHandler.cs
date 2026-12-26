using Control.Core.DTOs.Mqtt;

namespace Control.Infrastructure.Handlers;

/// <summary>
/// Сохраняет показания датчиков в базу данных
/// </summary>
public interface IStoreTelemetryDataHandler
{
    Task<bool> SaveAsync(MqttProcessingContext context);
}
