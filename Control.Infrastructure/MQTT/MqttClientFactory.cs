using MQTTnet;

namespace Control.Infrastructure.MQTT;

public interface IControlMqttClientFactory
{
    IMqttClient CreateClient();
}

public class ControlMqttClientFactory : IControlMqttClientFactory
{
    public IMqttClient CreateClient()
    {
        var factory = new MqttClientFactory();
        return factory.CreateMqttClient();
    }
}