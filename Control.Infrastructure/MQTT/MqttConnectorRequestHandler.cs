using System.Text.Json;
using Microsoft.Extensions.Logging;
using Control.Core.Constants;
using Control.Infrastructure.Licensing;

namespace Control.Infrastructure.MQTT;

/// <summary>
/// Разбор bootstrap-request и построение ответа. Запрос неизвестного типа и неразбираемый запрос игнорируются
/// (ответа нет).
/// </summary>
public sealed class MqttConnectorRequestHandler(IConnectorBootstrapService bootstrap,
    ILogger<MqttConnectorRequestHandler> logger)
{
    private static readonly JsonSerializerOptions Out = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.Never,
    };

    public async Task<string?> HandleRequestAsync(string connectorType, string payload, CancellationToken ct)
    {
        var type = LicensedConnectorTypes.Find(connectorType);
        if (type is null)
        {
            logger.LogWarning("Bootstrap: неизвестный тип коннектора {ConnectorType} — запрос игнорирован",
                ForLog(connectorType));
            return null;
        }

        Guid requestId;
        try
        {
            using var doc = JsonDocument.Parse(payload);
            if (doc.RootElement.ValueKind != JsonValueKind.Object ||
                !doc.RootElement.TryGetProperty("requestId", out var r) || r.ValueKind != JsonValueKind.String ||
                !Guid.TryParse(r.GetString(), out requestId) || requestId == Guid.Empty)
            {
                logger.LogWarning("{ConnectorType} bootstrap: запрос без валидного requestId — игнорирован",
                    type.DisplayName);
                return null;
            }
        }
        catch (JsonException)
        {
            logger.LogWarning("{ConnectorType} bootstrap: запрос не JSON — игнорирован", type.DisplayName);
            return null;
        }

        return JsonSerializer.Serialize(await bootstrap.BuildAsync(type, requestId, ct), Out);
    }

    /// <summary>Тип взят из топика, то есть из сети: в журнал — без управляющих символов и не длиннее 64.</summary>
    private static string ForLog(string value) =>
        new(value.Take(64).Select(c => char.IsControl(c) ? '?' : c).ToArray());
}
