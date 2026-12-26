using System.Globalization;
using System.Text.Json;
using Control.Core.DTOs.Mqtt;

namespace Control.Infrastructure.DemoTelemetry;

/// <summary>Значения датчиков по фазам и JSON телеметрии (MQTT-контракт v2).</summary>
public static class DemoTelemetryPayload
{
    private const string TimestampFormat = "yyyy-MM-dd'T'HH:mm:ss.fff'Z'";

    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    /// <summary>Положения шнека и формы с шумом ±10; подушка в конце впрыска — без шума.</summary>
    public static (decimal InjectionPosition, decimal MoldPosition) Positions(DemoPhase phase, decimal? cushion, Random random)
    {
        decimal Noisy(int value) => value + random.Next(-100, 101) / 10m;

        var injection = phase switch
        {
            DemoPhase.InjectionStart => Noisy(4150),
            DemoPhase.InjectionEnd => cushion ?? Noisy(3900),
            DemoPhase.Cooling => Noisy(3900),
            _ => Noisy(4200)
        };
        var mold = phase switch
        {
            DemoPhase.Opening => Noisy(2600),
            DemoPhase.Opened => Noisy(4800),
            _ => Noisy(350)
        };

        return (injection, mold);
    }

    public static string Topic(Guid immId) => $"control/imm/{immId}/telemetry";

    public static string Serialize(DemoTelemetryMessage message)
    {
        var sensors = new Dictionary<string, SignalValue>
        {
            ["MoldClosed"] = Flag(message.Phase < DemoPhase.Opening),
            ["Injection"] = Flag(message.Phase == DemoPhase.InjectionStart),
            ["MoldOpened"] = Flag(message.Phase == DemoPhase.Opened),
            ["InjectionPosition"] = Number(message.InjectionPosition),
            ["MoldPosition"] = Number(message.MoldPosition),
            ["cycleCounter"] = Number(message.CycleCounter)
        };

        // Имена датчиков — ключи словаря, политика именования их не меняет.
        return JsonSerializer.Serialize(new
        {
            Timestamp = message.TimestampUtc.ToString(TimestampFormat, CultureInfo.InvariantCulture),
            message.Mode,
            Sensors = sensors,
            message.CurrentCycle,
            message.LastCycle
        }, JsonOptions);
    }

    private static SignalValue Flag(bool value) => new(value ? "true" : "false", false);

    private static SignalValue Number(decimal value) => new(value.ToString(CultureInfo.InvariantCulture), false);
}
