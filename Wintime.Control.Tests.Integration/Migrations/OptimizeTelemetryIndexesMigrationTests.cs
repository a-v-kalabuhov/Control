using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql;
using Testcontainers.PostgreSql;
using Wintime.Control.Infrastructure.Data;
using Xunit;

namespace Wintime.Control.Tests.Integration.Migrations;

public class OptimizeTelemetryIndexesMigrationTests : IAsyncLifetime
{
    private const string TargetSuffix = "_OptimizeTelemetryIndexes";
    private const string NewIndexName = "IX_Telemetry_ImmId_Timestamp_ParameterName";

    private readonly PostgreSqlContainer _pg = new PostgreSqlBuilder()
        .WithImage("postgres:16-alpine")
        .Build();

    public Task InitializeAsync() => _pg.StartAsync();
    public Task DisposeAsync() => _pg.DisposeAsync().AsTask();

    [Fact]
    public async Task UpAndDown_ReplaceTelemetryIndexesWithExpectedColumnOrder()
    {
        await using var db = NewContext();
        var (migrator, target, previous) = await MigrateToPreviousAsync(db);
        AssertOriginalIndexes(await GetTelemetryIndexesAsync());

        await migrator.MigrateAsync(target);

        var migrated = await GetTelemetryIndexesAsync();
        migrated.Keys.Should().Equal(NewIndexName);
        migrated[NewIndexName].Should().Equal("ImmId", "Timestamp", "ParameterName");

        await migrator.MigrateAsync(previous);

        AssertOriginalIndexes(await GetTelemetryIndexesAsync());
    }

    [Fact]
    public async Task Up_WhenNewIndexCreationFails_RollsBackOldIndexDropsAndHistory()
    {
        await using var db = NewContext();
        var (migrator, target, _) = await MigrateToPreviousAsync(db);
        await db.Database.ExecuteSqlRawAsync(@"
CREATE TABLE ""TelemetryIndexConflict"" (""Id"" integer);
CREATE INDEX ""IX_Telemetry_ImmId_Timestamp_ParameterName""
    ON ""TelemetryIndexConflict"" (""Id"");");

        var act = async () => await migrator.MigrateAsync(target);

        var assertion = await act.Should().ThrowAsync<PostgresException>();
        assertion.Which.SqlState.Should().Be("42P07");
        AssertOriginalIndexes(await GetTelemetryIndexesAsync());
        (await db.Database.GetAppliedMigrationsAsync()).Should().NotContain(target);
    }

    private ControlDbContext NewContext() =>
        new(new DbContextOptionsBuilder<ControlDbContext>()
            .UseNpgsql(_pg.GetConnectionString())
            .Options);

    private static async Task<(IMigrator Migrator, string Target, string Previous)>
        MigrateToPreviousAsync(ControlDbContext db)
    {
        var migrator = db.GetService<IMigrator>();
        var all = db.Database.GetMigrations().ToList();
        var target = all.SingleOrDefault(m => m.EndsWith(TargetSuffix));
        target.Should().NotBeNull("миграция OptimizeTelemetryIndexes должна существовать");
        var targetIndex = all.IndexOf(target!);
        targetIndex.Should().BeGreaterThan(0);
        var previous = all[targetIndex - 1];
        await migrator.MigrateAsync(previous);
        return (migrator, target!, previous);
    }

    private async Task<IReadOnlyDictionary<string, string[]>> GetTelemetryIndexesAsync()
    {
        await using var connection = new NpgsqlConnection(_pg.GetConnectionString());
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(@"
SELECT index_class.relname, attribute.attname
FROM pg_class table_class
JOIN pg_namespace namespace ON namespace.oid = table_class.relnamespace
JOIN pg_index index_info ON index_info.indrelid = table_class.oid
JOIN pg_class index_class ON index_class.oid = index_info.indexrelid
CROSS JOIN LATERAL unnest(index_info.indkey) WITH ORDINALITY
    AS key(attribute_number, ordinal)
JOIN pg_attribute attribute
    ON attribute.attrelid = table_class.oid
   AND attribute.attnum = key.attribute_number
WHERE namespace.nspname = 'public'
  AND table_class.relname = 'Telemetry'
  AND NOT index_info.indisprimary
ORDER BY index_class.relname, key.ordinal;", connection);
        await using var reader = await command.ExecuteReaderAsync();
        var columnsByIndex = new Dictionary<string, List<string>>();
        while (await reader.ReadAsync())
        {
            var name = reader.GetString(0);
            if (!columnsByIndex.TryGetValue(name, out var columns))
                columnsByIndex[name] = columns = new List<string>();
            columns.Add(reader.GetString(1));
        }
        return columnsByIndex.ToDictionary(
            pair => pair.Key,
            pair => pair.Value.ToArray());
    }

    private static void AssertOriginalIndexes(
        IReadOnlyDictionary<string, string[]> indexes)
    {
        indexes.Keys.Should().BeEquivalentTo(new[]
        {
            "IX_Telemetry_ParameterName",
            "IX_Telemetry_ImmId_Timestamp",
            "IX_Telemetry_Imm_Param_Time"
        });
        indexes["IX_Telemetry_ParameterName"].Should().Equal("ParameterName");
        indexes["IX_Telemetry_ImmId_Timestamp"].Should().Equal("ImmId", "Timestamp");
        indexes["IX_Telemetry_Imm_Param_Time"].Should()
            .Equal("ImmId", "ParameterName", "Timestamp");
    }
}
