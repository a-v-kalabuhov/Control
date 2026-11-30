using System.Globalization;
using Wintime.Control.Core.Cache;

namespace Wintime.Control.Infrastructure.Handlers;

/// <summary>
/// Чистое отображение сырого значения сигнала в (ValueNumeric, ValueText)
/// по типу датчика из шаблона (перенесено из StoreTelemetryDataHandler, PZP-39).
/// </summary>
public static class TelemetrySensorValueMapper
{
    public static (decimal? Numeric, string? Text) Map(
        string parameterName, string rawValue, CachedTemplate? template)
    {
        if (parameterName == "cycleCounter")
        {
            return decimal.TryParse(rawValue, NumberStyles.Integer, CultureInfo.InvariantCulture, out var numC)
                ? (numC, null)
                : (null, rawValue);
        }

        var sensorType = template?.Sensors.FirstOrDefault(s => s.ParameterName == parameterName)?.ParameterType;
        switch (sensorType)
        {
            case "float":
                return decimal.TryParse(rawValue, NumberStyles.Float, CultureInfo.InvariantCulture, out var numF)
                    ? (numF, null)
                    : (null, rawValue);
            case "int":
                return decimal.TryParse(rawValue, NumberStyles.Integer, CultureInfo.InvariantCulture, out var numI)
                    ? (numI, null)
                    : (null, rawValue);
            default: // string, boolean, неизвестный датчик — сохраняем как текст
                return (null, rawValue);
        }
    }
}
