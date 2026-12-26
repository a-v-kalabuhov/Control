using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql;
using Control.Infrastructure.Data;
using Control.Tests.Integration.Infrastructure;
using Xunit;

namespace Control.Tests.Integration.Migrations;

public class CompactTelemetryStreamsMigrationTests : IAsyncLifetime
{
    private const string TargetSuffix = "_CompactTelemetryStreams";
    private static readonly Guid TemplateId = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid ImmId = Guid.Parse("22222222-2222-2222-2222-222222222222");

    private IntegrationTestDatabase? _db;

    public async Task InitializeAsync() =>
        _db = await IntegrationPostgresServer.CreateEmptyDatabaseAsync();

    public async Task DisposeAsync()
    {
        if (_db != null)
            await _db.DisposeAsync();
    }

    private ControlDbContext NewContext() =>
        new(new DbContextOptionsBuilder<ControlDbContext>()
            .UseNpgsql(_db!.ConnectionString)
            .Options);

    private async Task<(IMigrator Migrator, string Target, string Previous)> MigrateToPreviousAsync(
        ControlDbContext db)
    {
        var migrator = db.GetService<IMigrator>();
        var all = db.Database.GetMigrations().ToList();
        var target = all.SingleOrDefault(m => m.EndsWith(TargetSuffix));
        target.Should().NotBeNull("миграция CompactTelemetryStreams должна существовать");
        var targetIndex = all.IndexOf(target!);
        targetIndex.Should().BeGreaterThan(0);
        var previous = all[targetIndex - 1];
        await migrator.MigrateAsync(previous);
        return (migrator, target!, previous);
    }

    private async Task ExecuteSqlAsync(string sql)
    {
        await using var connection = new NpgsqlConnection(_db!.ConnectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync();
    }

    private async Task<IReadOnlyDictionary<string, object?>> QuerySingleAsync(string sql)
    {
        await using var connection = new NpgsqlConnection(_db!.ConnectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        await using var reader = await command.ExecuteReaderAsync();
        (await reader.ReadAsync()).Should().BeTrue("запрос должен вернуть хотя бы одну строку");
        var row = new Dictionary<string, object?>();
        for (var i = 0; i < reader.FieldCount; i++)
            row[reader.GetName(i)] = reader.IsDBNull(i) ? null : reader.GetValue(i);
        return row;
    }

    private async Task<List<IReadOnlyDictionary<string, object?>>> QueryAsync(string sql)
    {
        await using var connection = new NpgsqlConnection(_db!.ConnectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        await using var reader = await command.ExecuteReaderAsync();
        var rows = new List<IReadOnlyDictionary<string, object?>>();
        while (await reader.ReadAsync())
        {
            var row = new Dictionary<string, object?>();
            for (var i = 0; i < reader.FieldCount; i++)
                row[reader.GetName(i)] = reader.IsDBNull(i) ? null : reader.GetValue(i);
            rows.Add(row);
        }
        return rows;
    }

    private async Task SeedOldSchemaTelemetryAsync()
    {
        await ExecuteSqlAsync($$"""
            INSERT INTO "Templates" ("Id","Name","Manufacturer","Model","Version","Author","JsonConfig","IsActive","CreatedAt","UpdatedAt")
            VALUES ('{{TemplateId}}','T','M','Mod','1.0','A','{}',true, now(), now());
            INSERT INTO "Imms" ("Id","Name","TemplateId","IsActive","CreatedAt")
            VALUES ('{{ImmId}}','IMM-1','{{TemplateId}}',true, now());
            INSERT INTO "Telemetry" ("ImmId","Timestamp","ParameterName","ValueNumeric","ValueText") VALUES
              ('{{ImmId}}','2026-01-01T10:00:00Z','temp',100.5,NULL),
              ('{{ImmId}}','2026-01-01T10:01:00Z','temp',101.5,NULL),
              ('{{ImmId}}','2026-01-01T10:00:00Z','door',NULL,'true'),
              -- Физический повтор естественного ключа (повторная доставка): должен схлопнуться
              -- к значению строки с минимальным исходным Id (100.5, а не 999).
              ('{{ImmId}}','2026-01-01T10:00:00Z','temp',999.0,NULL);
            """);
    }

    [Fact]
    public async Task Up_MovesDataToStreamsAndCollapsesPhysicalDuplicates()
    {
        await using var db = NewContext();
        var (migrator, target, _) = await MigrateToPreviousAsync(db);
        await SeedOldSchemaTelemetryAsync();

        await migrator.MigrateAsync(target);

        var streams = await QueryAsync(
            "SELECT \"Id\", \"ImmId\", \"ParameterName\" FROM \"TelemetryStreams\" ORDER BY \"ParameterName\";");
        streams.Should().HaveCount(2);
        streams.Select(s => (string)s["ParameterName"]!).Should().Equal("door", "temp");
        streams.Should().OnlyContain(s => (Guid)s["ImmId"]! == ImmId);

        var tempStreamId = (int)streams.Single(s => (string)s["ParameterName"]! == "temp")["Id"]!;
        var doorStreamId = (int)streams.Single(s => (string)s["ParameterName"]! == "door")["Id"]!;

        var rows = await QueryAsync(
            "SELECT \"StreamId\", \"Timestamp\", \"ValueNumeric\", \"ValueText\" FROM \"Telemetry\" ORDER BY \"Timestamp\";");
        rows.Should().HaveCount(3, "четыре исходные строки минус один физический повтор");
        rows.Should().Contain(r =>
            (int)r["StreamId"]! == tempStreamId
            && (DateTime)r["Timestamp"]! == new DateTime(2026, 1, 1, 10, 0, 0, DateTimeKind.Utc)
            && (decimal)r["ValueNumeric"]! == 100.5m);
        rows.Should().Contain(r =>
            (int)r["StreamId"]! == tempStreamId
            && (DateTime)r["Timestamp"]! == new DateTime(2026, 1, 1, 10, 1, 0, DateTimeKind.Utc)
            && (decimal)r["ValueNumeric"]! == 101.5m);
        rows.Should().NotContain(r => r["ValueNumeric"] as decimal? == 999.0m,
            "повторная доставка сохраняет значение строки с минимальным исходным Id");
        rows.Should().Contain(r =>
            (int)r["StreamId"]! == doorStreamId && (string)r["ValueText"]! == "true");
    }

    [Fact]
    public async Task Up_CreatesFinalNamesIdentityByDefaultAndCascadeFks()
    {
        await using var db = NewContext();
        var (migrator, target, _) = await MigrateToPreviousAsync(db);

        await migrator.MigrateAsync(target);

        // Identity BY DEFAULT ('d'), не ALWAYS ('a')
        var identities = await QueryAsync("""
            SELECT c.relname, a.attidentity
            FROM pg_attribute a
            JOIN pg_class c ON c.oid = a.attrelid
            JOIN pg_namespace n ON n.oid = c.relnamespace
            WHERE n.nspname = 'public'
              AND c.relname IN ('Telemetry', 'TelemetryStreams')
              AND a.attname = 'Id';
            """);
        identities.Should().HaveCount(2);
        identities.Should().OnlyContain(r => (char)r["attidentity"]! == 'd');

        // Оба новых FK — CASCADE ('c'), с окончательными именами
        var fks = await QueryAsync("""
            SELECT conname, confdeltype FROM pg_constraint
            WHERE contype = 'f'
              AND conrelid IN ('"Telemetry"'::regclass, '"TelemetryStreams"'::regclass)
            ORDER BY conname;
            """);
        fks.Select(r => (string)r["conname"]!).Should().Equal(
            "FK_TelemetryStreams_Imms_ImmId", "FK_Telemetry_TelemetryStreams_StreamId");
        fks.Should().OnlyContain(r => (char)r["confdeltype"]! == 'c');

        // PK и индексы с окончательными именами
        var constraints = await QueryAsync("""
            SELECT conname, contype FROM pg_constraint
            WHERE conrelid IN ('"Telemetry"'::regclass, '"TelemetryStreams"'::regclass)
              AND contype IN ('p', 'u')
            ORDER BY conname;
            """);
        constraints.Select(r => (string)r["conname"]!).Should()
            .Contain("PK_Telemetry").And.Contain("PK_TelemetryStreams");

        var indexes = await QueryAsync("""
            SELECT ic.relname, ix.indisunique, ix.indisprimary,
                   pg_get_indexdef(ix.indexrelid) AS indexdef
            FROM pg_index ix
            JOIN pg_class tc ON tc.oid = ix.indrelid
            JOIN pg_class ic ON ic.oid = ix.indexrelid
            JOIN pg_namespace n ON n.oid = tc.relnamespace
            WHERE n.nspname = 'public' AND tc.relname IN ('Telemetry', 'TelemetryStreams')
            ORDER BY ic.relname;
            """);
        indexes.Select(r => (string)r["relname"]!).Should().BeEquivalentTo(
            "PK_Telemetry", "UX_Telemetry_StreamId_Timestamp",
            "PK_TelemetryStreams", "UX_TelemetryStreams_ImmId_ParameterName");
        var telemetryUniqueIndex = indexes.Single(r => (string)r["relname"]! == "UX_Telemetry_StreamId_Timestamp");
        ((bool)telemetryUniqueIndex["indisunique"]!).Should().BeTrue();
        ((bool)telemetryUniqueIndex["indisprimary"]!).Should().BeFalse();
        ((string)telemetryUniqueIndex["indexdef"]!).Should().EndWith("(\"StreamId\", \"Timestamp\")");
        var streamsUniqueIndex = indexes.Single(r => (string)r["relname"]! == "UX_TelemetryStreams_ImmId_ParameterName");
        ((bool)streamsUniqueIndex["indisunique"]!).Should().BeTrue();
        ((bool)streamsUniqueIndex["indisprimary"]!).Should().BeFalse();
        ((string)streamsUniqueIndex["indexdef"]!).Should().EndWith("(\"ImmId\", \"ParameterName\")");
    }

    [Fact]
    public async Task Up_RemovesOldColumnsAndIndexesAndKeepsNullability()
    {
        await using var db = NewContext();
        var (migrator, target, _) = await MigrateToPreviousAsync(db);

        await migrator.MigrateAsync(target);

        var columns = await QueryAsync("""
            SELECT attname, attnotnull FROM pg_attribute
            WHERE attrelid = '"Telemetry"'::regclass AND attnum > 0
            ORDER BY attname;
            """);
        columns.Select(r => (string)r["attname"]!).Should().BeEquivalentTo(
            "Id", "StreamId", "Timestamp", "ValueNumeric", "ValueText");
        columns.Should().NotContain(r =>
            (string)r["attname"]! == "ImmId" || (string)r["attname"]! == "ParameterName");
        columns.Where(r => (string)r["attname"]! is "Id" or "StreamId" or "Timestamp")
            .Should().OnlyContain(r => (bool)r["attnotnull"]!);
        columns.Where(r => (string)r["attname"]! is "ValueNumeric" or "ValueText")
            .Should().OnlyContain(r => !(bool)r["attnotnull"]!);

        var oldIndexes = await QueryAsync("""
            SELECT ic.relname FROM pg_index ix
            JOIN pg_class tc ON tc.oid = ix.indrelid
            JOIN pg_class ic ON ic.oid = ix.indexrelid
            JOIN pg_namespace n ON n.oid = tc.relnamespace
            WHERE n.nspname = 'public' AND tc.relname = 'Telemetry' AND NOT ix.indisprimary;
            """);
        oldIndexes.Select(r => (string)r["relname"]!).Should().Equal("UX_Telemetry_StreamId_Timestamp");
    }

    [Fact]
    public async Task Up_WhenCreationFails_RollsBackObjectsDataAndHistory()
    {
        await using var db = NewContext();
        var (migrator, target, _) = await MigrateToPreviousAsync(db);
        await SeedOldSchemaTelemetryAsync();
        // Конфликт имени: CREATE TABLE "Telemetry_new" упадёт с 42P07
        await ExecuteSqlAsync("CREATE TABLE \"Telemetry_new\" (\"Id\" integer);");

        var act = async () => await migrator.MigrateAsync(target);

        var assertion = await act.Should().ThrowAsync<PostgresException>();
        assertion.Which.SqlState.Should().Be("42P07");

        // Справочник не создан, старая таблица на месте со всеми строками, история не записана
        var objects = await QueryAsync("""
            SELECT c.relname FROM pg_class c
            JOIN pg_namespace n ON n.oid = c.relnamespace
            WHERE n.nspname = 'public' AND c.relkind = 'r'
              AND c.relname IN ('Telemetry', 'TelemetryStreams');
            """);
        objects.Select(r => (string)r["relname"]!).Should().Equal("Telemetry");
        var oldRow = await QuerySingleAsync("SELECT count(*) AS cnt FROM \"Telemetry\";");
        ((long)oldRow["cnt"]!).Should().Be(4);
        (await db.Database.GetAppliedMigrationsAsync()).Should().NotContain(target);
    }

    [Fact]
    public async Task Down_RestoresWideSchemaAndAllLogicalValues()
    {
        await using var db = NewContext();
        var (migrator, target, previous) = await MigrateToPreviousAsync(db);
        await SeedOldSchemaTelemetryAsync();
        await migrator.MigrateAsync(target);

        await migrator.MigrateAsync(previous);

        // Схема: старые колонки, справочник удалён
        var columns = await QueryAsync("""
            SELECT attname FROM pg_attribute
            WHERE attrelid = '"Telemetry"'::regclass AND attnum > 0
            ORDER BY attname;
            """);
        columns.Select(r => (string)r["attname"]!).Should().BeEquivalentTo(
            "Id", "ImmId", "Timestamp", "ParameterName", "ValueNumeric", "ValueText");

        var objects = await QueryAsync("""
            SELECT c.relname FROM pg_class c
            JOIN pg_namespace n ON n.oid = c.relnamespace
            WHERE n.nspname = 'public' AND c.relkind = 'r' AND c.relname = 'TelemetryStreams';
            """);
        objects.Should().BeEmpty();

        // Три прежних дополнительных индекса
        var indexes = await QueryAsync("""
            SELECT ic.relname FROM pg_index ix
            JOIN pg_class tc ON tc.oid = ix.indrelid
            JOIN pg_class ic ON ic.oid = ix.indexrelid
            JOIN pg_namespace n ON n.oid = tc.relnamespace
            WHERE n.nspname = 'public' AND tc.relname = 'Telemetry' AND NOT ix.indisprimary
            ORDER BY ic.relname;
            """);
        indexes.Select(r => (string)r["relname"]!).Should().Equal(
            "IX_Telemetry_ImmId_Timestamp", "IX_Telemetry_Imm_Param_Time", "IX_Telemetry_ParameterName");

        // Все сохранённые логические значения (повтор схлопнут ещё в Up — 3 строки)
        var rows = await QueryAsync(
            "SELECT \"ImmId\", \"Timestamp\", \"ParameterName\", \"ValueNumeric\", \"ValueText\" FROM \"Telemetry\" ORDER BY \"Timestamp\";");
        rows.Should().HaveCount(3);
        rows.Should().OnlyContain(r => (Guid)r["ImmId"]! == ImmId);
        rows.Should().Contain(r =>
            (string)r["ParameterName"]! == "temp" && (decimal)r["ValueNumeric"]! == 100.5m);
        rows.Should().Contain(r =>
            (string)r["ParameterName"]! == "temp"
            && (DateTime)r["Timestamp"]! == new DateTime(2026, 1, 1, 10, 1, 0, DateTimeKind.Utc)
            && (decimal)r["ValueNumeric"]! == 101.5m);
        rows.Should().Contain(r =>
            (string)r["ParameterName"]! == "door" && (string)r["ValueText"]! == "true");

        var fk = await QuerySingleAsync("""
            SELECT conname, confdeltype FROM pg_constraint
            WHERE conrelid = '"Telemetry"'::regclass AND contype = 'f';
            """);
        ((string)fk["conname"]!).Should().Be("FK_Telemetry_Imms_ImmId");
        ((char)fk["confdeltype"]!).Should().Be('c');
    }

    [Fact]
    public async Task ModelSnapshot_HasNoPendingChanges()
    {
        await using var db = NewContext();
        await db.Database.MigrateAsync();

        var migrationsAssembly = db.GetService<IMigrationsAssembly>();
        var differ = db.GetService<IMigrationsModelDiffer>();
        var differences = differ.GetDifferences(
            migrationsAssembly.ModelSnapshot!.Model.GetRelationalModel(),
            db.GetService<IDesignTimeModel>().Model.GetRelationalModel());

        differences.Should().BeEmpty("модель EF и snapshot последней миграции должны совпадать");
    }
}
