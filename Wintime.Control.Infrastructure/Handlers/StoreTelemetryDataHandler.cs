using Microsoft.Extensions.Logging;
using System.Globalization;
using Wintime.Control.Core.DTOs.Mqtt;
using Wintime.Control.Core.Entities;
using Wintime.Control.Infrastructure.Data;

namespace Wintime.Control.Infrastructure.Handlers;

public class StoreTelemetryDataHandler : IStoreTelemetryDataHandler
{
    private readonly ControlDbContext _dbContext;
    private readonly ILogger<StoreTelemetryDataHandler> _logger;

    public StoreTelemetryDataHandler(ControlDbContext dbContext, ILogger<StoreTelemetryDataHandler> logger)
    {
        _dbContext = dbContext;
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

        // PZP-39: разрешаем пары (ImmId, ParameterName) в StreamId, лениво создавая потоки.
        // Промежуточная версия без кеша; финальная — TelemetryStreamResolver (Task 3).
        var names = entries.Select(e => e.Name).Distinct(StringComparer.Ordinal).ToArray();
        var streams = await Microsoft.EntityFrameworkCore.EntityFrameworkQueryableExtensions
            .ToDictionaryAsync(
                _dbContext.TelemetryStreams.Where(s => s.ImmId == immId && names.Contains(s.ParameterName)),
                s => s.ParameterName, s => s.Id, StringComparer.Ordinal);

        var created = new List<TelemetryStream>();
        foreach (var name in names.Where(n => !streams.ContainsKey(n)))
        {
            var stream = new TelemetryStream { ImmId = immId, ParameterName = name };
            _dbContext.TelemetryStreams.Add(stream);
            created.Add(stream);
        }
        if (created.Count > 0)
        {
            await _dbContext.SaveChangesAsync();
            foreach (var stream in created)
                streams[stream.ParameterName] = stream.Id;
        }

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
