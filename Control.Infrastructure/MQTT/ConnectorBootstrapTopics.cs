namespace Control.Infrastructure.MQTT;

/// <summary>Топики bootstrap коннекторов: control/connectors/{type}/bootstrap/request|response.</summary>
public static class ConnectorBootstrapTopics
{
    /// <summary>Маска, а не топики известных типов: запрос неизвестного типа тоже должен дойти и попасть в журнал.</summary>
    public const string RequestFilter = "control/connectors/+/bootstrap/request";

    /// <summary>Выделяет тип из топика запроса. Известен ли тип, не проверяет.</summary>
    public static bool TryParseRequest(string topic, out string connectorType)
    {
        var levels = topic.Split('/');
        if (levels is ["control", "connectors", { Length: > 0 } type, "bootstrap", "request"])
        {
            connectorType = type;
            return true;
        }
        connectorType = string.Empty;
        return false;
    }

    public static string Response(string connectorType) => $"control/connectors/{connectorType}/bootstrap/response";
}
