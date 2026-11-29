using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Wintime.Control.Core.Cache;
using Wintime.Control.Core.DTOs.Imm;
using Wintime.Control.Core.DTOs.Mqtt;
using Wintime.Control.Core.Entities;
using Wintime.Control.Infrastructure.Data;
using Wintime.Control.Infrastructure.Handlers;
using Wintime.Control.Tests.Integration.Infrastructure;
using Xunit;

namespace Wintime.Control.Tests.Integration.TelemetryStorage;

[Collection("Integration")]
public class StoreTelemetryDataHandlerTests : IClassFixture<IntegrationTestFactory>
{
    private readonly IntegrationTestFactory _factory;
    public StoreTelemetryDataHandlerTests(IntegrationTestFactory factory) => _factory = factory;

    // Второй позиционный параметр SensorTemplate — ParameterName: он обязан совпадать
    // с именем сигнала в сообщении (маппер сопоставляет именно по нему).
    private static readonly SensorTemplate[] Sensors =
    [
        new("temp", "temp", "float", 0, null, false),
        new("door", "door", "boolean", 0, null, false),
    ];

    private static MqttProcessingContext BuildContext(
        Guid immId, Dictionary<string, SignalValue> sensors, DateTime? timestampUtc = null)
        => new(
            Guid.NewGuid(),
            $"control/imm/{immId}/telemetry",
            "{}",
            new MqttTelemetryMessage
            {
                TimestampUtc = timestampUtc ?? DateTime.UtcNow,
                DeviceId = immId.ToString(),
                Mode = "auto",
                Sensors = sensors
            },
            new ImmDto { Id = immId, Name = "IMM", TemplateId = Guid.NewGuid(), IsActive = true },
            new CachedTemplate(Guid.NewGuid(), "T", DateTime.UtcNow, 60, Sensors));

    private async Task SaveWithScopeAsync(
        Guid immId, Dictionary<string, SignalValue> sensors, DateTime? timestampUtc = null)
    {
        using var scope = _factory.Services.CreateScope();
        var handler = scope.ServiceProvider.GetRequiredService<IStoreTelemetryDataHandler>();
        await handler.SaveAsync(BuildContext(immId, sensors, timestampUtc));
    }

    private async Task<List<Telemetry>> ReadRowsAsync(Guid immId)
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ControlDbContext>();
        return await db.Telemetry.AsNoTracking().Include(t => t.Stream)
            .Where(t => t.Stream.ImmId == immId)
            .OrderBy(t => t.Timestamp).ThenBy(t => t.Stream.ParameterName)
            .ToListAsync();
    }

    [Fact]
    public async Task MixedBatch_SavesNumericAndTextValuesWithNulls()
    {
        var immId = await _factory.CreateFreshImmAsync();
        var ts = new DateTime(2026, 1, 1, 12, 0, 0, DateTimeKind.Utc);

        await SaveWithScopeAsync(immId, new Dictionary<string, SignalValue>
        {
            ["temp"] = new("218.4", Error: false),
            ["door"] = new("true", Error: false),
            ["cycleCounter"] = new("42", Error: false),
        }, ts);

        var rows = await ReadRowsAsync(immId);
        rows.Should().HaveCount(3);
        rows.Should().Contain(r => r.Stream.ParameterName == "temp" && r.ValueNumeric == 218.4m && r.ValueText == null);
        rows.Should().Contain(r => r.Stream.ParameterName == "door" && r.ValueNumeric == null && r.ValueText == "true");
        rows.Should().Contain(r => r.Stream.ParameterName == "cycleCounter" && r.ValueNumeric == 42m && r.ValueText == null);
    }

    [Fact]
    public async Task NumericOnlyBatch_AllTextArrayNull_SavesCorrectly()
    {
        var immId = await _factory.CreateFreshImmAsync();

        await SaveWithScopeAsync(immId, new Dictionary<string, SignalValue>
        {
            ["temp"] = new("1.5", Error: false),
            ["cycleCounter"] = new("7", Error: false),
        });

        var rows = await ReadRowsAsync(immId);
        rows.Should().HaveCount(2);
        rows.Should().OnlyContain(r => r.ValueText == null && r.ValueNumeric != null);
    }

    [Fact]
    public async Task TextOnlyBatch_AllNumericArrayNull_SavesCorrectly()
    {
        var immId = await _factory.CreateFreshImmAsync();

        await SaveWithScopeAsync(immId, new Dictionary<string, SignalValue>
        {
            ["door"] = new("false", Error: false),
        });

        var rows = await ReadRowsAsync(immId);
        rows.Should().ContainSingle();
        rows[0].ValueNumeric.Should().BeNull();
        rows[0].ValueText.Should().Be("false");
    }

    [Fact]
    public async Task RepeatDelivery_SkipsExistingMeasurementWithoutOverwrite()
    {
        var immId = await _factory.CreateFreshImmAsync();
        var ts = new DateTime(2026, 1, 1, 12, 0, 0, DateTimeKind.Utc);

        await SaveWithScopeAsync(immId, new Dictionary<string, SignalValue>
        { ["temp"] = new("100.0", Error: false) }, ts);
        // Повторная доставка того же измерения с другим значением
        await SaveWithScopeAsync(immId, new Dictionary<string, SignalValue>
        { ["temp"] = new("999.0", Error: false) }, ts);

        var rows = await ReadRowsAsync(immId);
        rows.Should().ContainSingle();
        rows[0].ValueNumeric.Should().Be(100.0m, "сохранённое значение не перезаписывается");
    }

    [Fact]
    public async Task DuplicateInsideSingleCommand_IsSkipped()
    {
        var immId = await _factory.CreateFreshImmAsync();
        using var resolverScope = _factory.Services.CreateScope();
        var resolver = resolverScope.ServiceProvider.GetRequiredService<Core.Interfaces.ITelemetryStreamResolver>();
        var streams = await resolver.ResolveForWriteAsync(immId, new[] { "temp" });
        var ts = new DateTime(2026, 1, 1, 12, 0, 0, DateTimeKind.Utc);

        using (var dbScope = _factory.Services.CreateScope())
        {
            var db = dbScope.ServiceProvider.GetRequiredService<ControlDbContext>();
            await db.Database.ExecuteSqlRawAsync(
                TelemetryBatchInsert.Sql,
                TelemetryBatchInsert.CreateParameters(
                    [streams["temp"], streams["temp"]], [ts, ts], [1.0m, 2.0m], [null, null])
                    .Cast<object>().ToArray());
        }

        var rows = await ReadRowsAsync(immId);
        rows.Should().ContainSingle("повтор внутри одной команды пропускается");
    }

    [Fact]
    public async Task FkViolation_IsNotSuppressed()
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ControlDbContext>();
        var ts = new DateTime(2026, 1, 1, 12, 0, 0, DateTimeKind.Utc);

        var act = async () => await db.Database.ExecuteSqlRawAsync(
            TelemetryBatchInsert.Sql,
            TelemetryBatchInsert.CreateParameters([int.MaxValue], [ts], [1.0m], [null])
                .Cast<object>().ToArray());

        var assertion = await act.Should().ThrowAsync<PostgresException>();
        assertion.Which.SqlState.Should().Be("23503", "адресованный конфликт не подавляет ошибку FK");
    }

    [Fact]
    public async Task NonUtcTimestamp_RejectedBeforeSql()
    {
        var immId = await _factory.CreateFreshImmAsync();
        using var scope = _factory.Services.CreateScope();
        var handler = scope.ServiceProvider.GetRequiredService<IStoreTelemetryDataHandler>();
        var context = BuildContext(immId,
            new Dictionary<string, SignalValue> { ["temp"] = new("1.0", Error: false) },
            new DateTime(2026, 1, 1, 12, 0, 0, DateTimeKind.Unspecified));

        var act = async () => await handler.SaveAsync(context);

        await act.Should().ThrowAsync<ArgumentException>();
        (await ReadRowsAsync(immId)).Should().BeEmpty();
    }
}
