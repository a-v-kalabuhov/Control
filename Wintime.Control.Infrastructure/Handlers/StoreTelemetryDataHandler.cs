using Microsoft.Extensions.Logging;
using System.Globalization;
using Wintime.Control.Core.DTOs.Mqtt;
using Wintime.Control.Core.Entities;
using Wintime.Control.Infrastructure.Data;

namespace Wintime.Control.Infrastructure.Handlers;

public class StoreTelemetryDataHandler : IStoreTelemetryDataHandler
{
    private readonly ControlDbContext _dbContext;
    private readonly Wintime.Control.Core.Interfaces.ITelemetryStreamResolver _streamResolver;
    private readonly ILogger<StoreTelemetryDataHandler> _logger;

    public StoreTelemetryDataHandler(
        ControlDbContext dbContext,
        Wintime.Control.Core.Interfaces.ITelemetryStreamResolver streamResolver,
        ILogger<StoreTelemetryDataHandler> logger)
    {
        _dbContext = dbContext;
        _streamResolver = streamResolver;
        _logger = logger;
    }

    public async Task<bool> SaveAsync(MqttProcessingContext context)
    {
        var data = context.Data!;
        var immId = context.Device!.Id;
        var timestamp = data.TimestampUtc;

        var sensorsByName = context.Template!.Sensors.ToDictionary(s => s.ParameterName);

        var entries = new List<(string Name, decimal? Numeric, string? Text)>(data.Sensors.Count);

        foreach (var (name, sv) in data.Sensors)
        {
            decimal? numeric = null;
            string? text = null;

            if (name == "cycleCounter")
            {
                if (decimal.TryParse(sv.Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var numC))
                    numeric = numC;
                else
                    text = sv.Value;
            }
            else if (sensorsByName.TryGetValue(name, out var sensorTemplate))
            {
                switch (sensorTemplate.ParameterType)
                {
                    case "float":
                        if (decimal.TryParse(sv.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var numF))
                            numeric = numF;
                        else
                            text = sv.Value;
                        break;
                    case "int":
                        if (decimal.TryParse(sv.Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var numI))
                            numeric = numI;
                        else
                            text = sv.Value;
                        break;
                    default: // string, boolean
                        text = sv.Value;
                        break;
                }
            }
            else
            {
                text = sv.Value; // неизвестный датчик — сохраняем как текст
            }

            entries.Add((name, numeric, text));
        }

        if (entries.Count == 0)
        {
            _logger.LogWarning("IMM {ImmId}: no sensor readings to save, message {MessageId}", immId, context.MessageId);
            return false;
        }

        var streams = await _streamResolver.ResolveForWriteAsync(
            immId, entries.Select(e => e.Name).ToArray());

        _dbContext.Telemetry.AddRange(entries.Select(e => new Telemetry
        {
            StreamId = streams[e.Name],
            Timestamp = timestamp,
            ValueNumeric = e.Numeric,
            ValueText = e.Text
        }));
        await _dbContext.SaveChangesAsync();

        _logger.LogDebug("IMM {ImmId}: saved {Count} telemetry rows at {Timestamp:O}", immId, entries.Count, timestamp);

        return true;
    }
}
