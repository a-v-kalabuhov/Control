using Control.Core.DTOs.Mqtt;

namespace Control.Infrastructure.MQTT;

public interface IMessageProcessor
{
    bool Enqueue(MqttProcessingContext context);
}