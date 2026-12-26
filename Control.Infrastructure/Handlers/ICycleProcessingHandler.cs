using Control.Core.DTOs.Mqtt;

namespace Control.Infrastructure.Handlers;

public interface ICycleProcessingHandler
{
    System.Threading.Tasks.Task ProcessAsync(MqttProcessingContext context, CancellationToken ct = default);
}
