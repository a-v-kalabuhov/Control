using System.Text.Json;
using Microsoft.Extensions.Logging;
using Wintime.Control.Infrastructure.Licensing;

namespace Wintime.Control.Infrastructure.MQTT;

/// <summary>Разбор bootstrap-request и построение ответа. Неразбираемый запрос игнорируется (ответа нет).</summary>
public sealed class MqttConnectorRequestHandler(IConnectorBootstrapService bootstrap,
    ILogger<MqttConnectorRequestHandler> logger)
{
    private static readonly JsonSerializerOptions Out = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.Never,
    };

    public async Task<string?> HandleRequestAsync(string payload, CancellationToken ct)
    {
        Guid requestId;
        try
        {
            using var doc = JsonDocument.Parse(payload);
            if (doc.RootElement.ValueKind != JsonValueKind.Object ||
                !doc.RootElement.TryGetProperty("requestId", out var r) || r.ValueKind != JsonValueKind.String ||
                !Guid.TryParse(r.GetString(), out requestId) || requestId == Guid.Empty)
            {
                logger.LogWarning("USR-Modbus bootstrap: запрос без валидного requestId — игнорирован");
                return null;
            }
        }
        catch (JsonException)
        {
            logger.LogWarning("USR-Modbus bootstrap: запрос не JSON — игнорирован");
            return null;
        }

        return JsonSerializer.Serialize(await bootstrap.BuildAsync(requestId, ct), Out);
    }
}
