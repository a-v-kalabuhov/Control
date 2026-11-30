using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Wintime.Control.Core.DTOs.Mqtt;
using Wintime.Control.Core.Interfaces;
using Wintime.Control.Infrastructure.Data;

namespace Wintime.Control.Infrastructure.Handlers;

public class StoreTelemetryDataHandler : IStoreTelemetryDataHandler
{
    private readonly ControlDbContext _dbContext;
    private readonly ITelemetryStreamResolver _streamResolver;
    private readonly ILogger<StoreTelemetryDataHandler> _logger;

    public StoreTelemetryDataHandler(
        ControlDbContext dbContext,
        ITelemetryStreamResolver streamResolver,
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

        if (data.Sensors.Count == 0)
        {
            _logger.LogWarning("IMM {ImmId}: no sensor readings to save, message {MessageId}", immId, context.MessageId);
            return false;
        }

        var streamIdsByName = await _streamResolver.ResolveForWriteAsync(
            immId, data.Sensors.Keys.ToArray());

        var count = data.Sensors.Count;
        var streamIds = new int[count];
        var timestamps = new DateTime[count];
        var numerics = new decimal?[count];
        var texts = new string?[count];

        var index = 0;
        foreach (var (name, sv) in data.Sensors)
        {
            var (numeric, text) = TelemetrySensorValueMapper.Map(name, sv.Value, context.Template);
            streamIds[index] = streamIdsByName[name];
            timestamps[index] = timestamp;
            numerics[index] = numeric;
            texts[index] = text;
            index++;
        }

        // Непустое корректное сообщение считается успешно обработанным, даже если все его
        // измерения уже существовали (ON CONFLICT DO NOTHING пропускает повторные доставки).
        await _dbContext.Database.ExecuteSqlRawAsync(
            TelemetryBatchInsert.Sql,
            TelemetryBatchInsert.CreateParameters(streamIds, timestamps, numerics, texts)
                .Cast<object>().ToArray());

        _logger.LogDebug("IMM {ImmId}: saved {Count} telemetry rows at {Timestamp:O}", immId, count, timestamp);

        return true;
    }
}
