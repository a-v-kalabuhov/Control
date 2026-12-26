using Control.Core.Cache;
using Control.Core.DTOs.Imm;

namespace Control.Core.DTOs.Mqtt;

public record MqttProcessingContext(
    Guid MessageId,
    string Topic,
    string Payload,
    MqttTelemetryMessage? Data,
    ImmDto? Device,
    CachedTemplate? Template
);
